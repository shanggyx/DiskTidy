using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace DiskTidy {
// A report keeps only the longest leaderboards, not a second copy of the file tree.
public sealed class SpacePart {
    public string Full;
    public long Bytes,Files;
}
public sealed class SpaceSeries {
    public long Total;
    public List<SpacePart> Files,Folders,Children;
}
public sealed class SpaceIndex {
    public const int Limit=100;
    public string Root;
    public long FileCount,FolderCount,Shared;
    public SpaceSeries Physical,Logical;
}
internal sealed class SpaceBuilder {
    sealed class Leaders {
        static readonly IComparer<SpacePart> Order=Comparer<SpacePart>.Create((a,b)=>{
            int size=b.Bytes.CompareTo(a.Bytes);
            if(size!=0)return size;
            int byName=StringComparer.OrdinalIgnoreCase.Compare(a.Full,b.Full);
            return byName!=0?byName:StringComparer.Ordinal.Compare(a.Full,b.Full);
        });
        readonly SortedSet<SpacePart> best=new SortedSet<SpacePart>(Order);
        public void Add(string path,long size,long count){
            if(best.Count==SpaceIndex.Limit && size<best.Max.Bytes)return;
            best.Add(new SpacePart{Full=path,Bytes=size,Files=count});
            if(best.Count>SpaceIndex.Limit)best.Remove(best.Max);
        }
        public List<SpacePart> List(){return best.ToList();}
    }
    sealed class Folder {
        public string Path;
        public Folder Parent;
        public long Logical,Physical,Files;
    }
    readonly Dictionary<string,Folder> tree=new Dictionary<string,Folder>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<char,HashSet<ulong>> seen=new Dictionary<char,HashSet<ulong>>();
    readonly Leaders disk=new Leaders(),logical=new Leaders();
    long bytes,allocated,files,duplicates;
    string root;
    bool physicalKnown=true;
    public SpaceBuilder(string scope){root=scope;}
    public static string Parent(string path){
        if(path.Length<=3)return null;
        int cut=path.LastIndexOf('\\');
        return cut<2?null:path.Substring(0,cut==2?3:cut);
    }
    public void IncludeScope(string path){
        if(root==null){root=path;return;}
        while(root.Length!=0 && !Store.Under(path,root))root=Parent(root)??"";
    }
    Folder Lookup(string path){
        Folder folder;
        if(tree.TryGetValue(path,out folder)){
            if(root!=null && path.Length<root.Length)IncludeScope(path);
            return folder;
        }
        IncludeScope(path);
        Folder first=null,child=null;
        while(path!=null){
            bool known=tree.TryGetValue(path,out folder);
            if(!known)tree.Add(path,folder=new Folder{Path=path});
            if(child!=null)child.Parent=folder;
            if(known)break;
            if(first==null)first=folder;
            child=folder;path=Parent(path);
        }
        return first;
    }
    bool Shared(string path,string index){
        ulong number;
        if(String.IsNullOrEmpty(index) || !index.StartsWith("0x",StringComparison.OrdinalIgnoreCase) ||
            !UInt64.TryParse(index.Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out number) ||
            number==0 || number==UInt64.MaxValue)return false;
        char drive=Char.ToUpperInvariant(path[0]);
        HashSet<ulong> ids;
        if(!seen.TryGetValue(drive,out ids))seen.Add(drive,ids=new HashSet<ulong>());
        return !ids.Add(number);
    }
    public void Add(string path,long size,string physical,string index){
        long usage;
        if(!Int64.TryParse(physical,NumberStyles.None,CultureInfo.InvariantCulture,out usage))
            physicalKnown=false;
        // A hard link has a distinct name but shares the allocation. Attribute the bytes
        // once, at the first path in the report. File indexes are local to each volume.
        if(physicalKnown && Shared(path,index)){usage=0;duplicates++;}
        if(!physicalKnown)usage=0;
        checked{
            bytes+=size;allocated+=usage;files++;
            for(var node=Lookup(Parent(path));node!=null;node=node.Parent){
                node.Logical+=size;node.Physical+=usage;node.Files++;
            }
        }
        logical.Add(path,size,1);
        if(physicalKnown && usage>0)disk.Add(path,usage,1);
    }
    public SpaceIndex Finish(CancellationToken token){
        var d=new Leaders();var l=new Leaders();var dc=new Leaders();var lc=new Leaders();
        long count=0;
        var scope=root??"";
        foreach(var node in tree.Values){
            if((count&2047)==0)token.ThrowIfCancellationRequested();
            if(scope!="" && (node.Path.Length<=scope.Length || !Store.Under(node.Path,scope)))continue;
            count++;
            bool direct=scope==""?node.Parent==null:node.Parent!=null&&String.Equals(node.Parent.Path,scope,StringComparison.OrdinalIgnoreCase);
            l.Add(node.Path,node.Logical,node.Files);
            if(direct)lc.Add(node.Path,node.Logical,node.Files);
            if(physicalKnown && node.Physical>0){
                d.Add(node.Path,node.Physical,node.Files);
                if(direct)dc.Add(node.Path,node.Physical,node.Files);
            }
        }
        token.ThrowIfCancellationRequested();
        return new SpaceIndex{
            Root=scope,FileCount=files,FolderCount=count,Shared=duplicates,
            Logical=new SpaceSeries{Total=bytes,Files=logical.List(),Folders=l.List(),Children=lc.List()},
            Physical=physicalKnown?new SpaceSeries{Total=allocated,Files=disk.List(),Folders=d.List(),Children=dc.List()}:null
        };
    }
}
}
