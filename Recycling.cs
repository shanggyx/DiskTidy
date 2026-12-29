using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Runtime.ExceptionServices;

namespace DiskTidy {
// Ask the Windows shell to recycle exactly one checked file. A request for
// direct deletion is vetoed in PreDeleteItem, even if the bin is disabled.
internal static class Recycling {
    const uint Silent=0x0004,NoConfirmation=0x0010,NoConfirmMkdir=0x0200,NoErrorUi=0x0400;
    const uint RecycleOnly=0x00080000,StopOnError=0x00100000,NoRecurseLinks=0x8000;
    const uint Recyclable=0x80,FileSystemPath=0x80058000;
    const int Abort=unchecked((int)0x80004004);
    [ComImport,Guid("3AD05575-8857-4850-9277-11B85BDB8E09")] class FileOperation {}
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem {
        void BindToHandler(IntPtr context,ref Guid handler,ref Guid iid,out IntPtr result);
        void GetParent(out IShellItem item);
        void GetDisplayName(uint kind,out IntPtr value);
    }
    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation {
        void Advise(ISink sink,out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)]string s);
        void SetProgressDialog(IntPtr dlg);
        void SetProperties(IntPtr arr);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IShellItem item,IntPtr name,IntPtr sink);
        void RenameItems(IntPtr items,IntPtr name);
        void MoveItem(IShellItem item,IShellItem dest,[MarshalAs(UnmanagedType.LPWStr)]string name,IntPtr sink);
        void MoveItems(IntPtr items,IShellItem dest);
        void CopyItem(IShellItem item,IShellItem dest,IntPtr name,IntPtr sink);
        void CopyItems(IntPtr items,IShellItem dest);
        void DeleteItem(IShellItem item,ISink sink);
        void DeleteItems(IntPtr items);
        void NewItem(IShellItem dest,uint attributes,IntPtr name,IntPtr template,IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)]out bool aborted);
    }
    [ComVisible(true),Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ISink {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hr);
        [PreserveSig] int PreRenameItem(uint f,IntPtr a,IntPtr b);
        [PreserveSig] int PostRenameItem(uint f,IntPtr a,IntPtr b,int hr,IntPtr c);
        [PreserveSig] int PreMoveItem(uint f,IntPtr a,IntPtr b,IntPtr c);
        [PreserveSig] int PostMoveItem(uint f,IntPtr a,IntPtr b,IntPtr c,int hr,IntPtr d);
        [PreserveSig] int PreCopyItem(uint f,IntPtr a,IntPtr b,IntPtr c);
        [PreserveSig] int PostCopyItem(uint f,IntPtr a,IntPtr b,IntPtr c,int hr,IntPtr d);
        [PreserveSig] int PreDeleteItem(uint f,IntPtr item);
        [PreserveSig] int PostDeleteItem(uint f,IntPtr item,int hr,IntPtr recycled);
        [PreserveSig] int PreNewItem(uint f,IntPtr dir,IntPtr name);
        [PreserveSig] int PostNewItem(uint f,IntPtr dir,IntPtr name,IntPtr template,uint attrs,int hr,IntPtr item);
        [PreserveSig] int UpdateProgress(uint total,uint complete);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    public class Guard:ISink {
        public string Expected,Failure="";
        public Action Verify;
        public bool Started,Recycled;
#if QA
        internal IShellItem Returned;
        internal bool Capture;
        internal uint Flags;
#endif
        public int StartOperations(){return 0;}
        public int FinishOperations(int hr){return 0;}
        public int PreRenameItem(uint f,IntPtr a,IntPtr b){return Abort;}
        public int PostRenameItem(uint f,IntPtr a,IntPtr b,int hr,IntPtr c){return 0;}
        public int PreMoveItem(uint f,IntPtr a,IntPtr b,IntPtr c){return Abort;}
        public int PostMoveItem(uint f,IntPtr a,IntPtr b,IntPtr c,int hr,IntPtr d){return 0;}
        public int PreCopyItem(uint f,IntPtr a,IntPtr b,IntPtr c){return Abort;}
        public int PostCopyItem(uint f,IntPtr a,IntPtr b,IntPtr c,int hr,IntPtr d){return 0;}
        public int PreNewItem(uint f,IntPtr dir,IntPtr name){return Abort;}
        public int PostNewItem(uint f,IntPtr dir,IntPtr name,IntPtr template,uint attrs,int hr,IntPtr item){return 0;}
        public int UpdateProgress(uint total,uint complete){return 0;}
        public int ResetTimer(){return 0;}
        public int PauseTimer(){return 0;}
        public int ResumeTimer(){return 0;}
        public int PreDeleteItem(uint flags,IntPtr ptr){
#if QA
            Flags=flags;
#endif
            if(Started || (flags&Recyclable)==0 || ptr==IntPtr.Zero){
                Failure="此文件无法送入 Windows 回收站，已阻止直接删除。";return Abort;
            }
            try{
                var item=(IShellItem)Marshal.GetObjectForIUnknown(ptr);
                IntPtr p;item.GetDisplayName(FileSystemPath,out p);
                try{
                    if(!String.Equals(Marshal.PtrToStringUni(p),Expected,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("待删除文件与核对清单不符。");
                }finally{Marshal.FreeCoTaskMem(p);}
                Verify();Started=true;
                return 0;
            }catch(Exception ex){Failure=ex.Message;return Abort;}
        }
        public int PostDeleteItem(uint flags,IntPtr ptr,int hr,IntPtr recycled){
            Recycled=Started && hr>=0 && recycled!=IntPtr.Zero;
#if QA
            if(Capture && Recycled)Returned=(IShellItem)Marshal.GetObjectForIUnknown(recycled);
#endif
            if(!Recycled && Failure=="")Failure="Windows 未确认回收结果，请核对文件和回收站。";
            return 0;
        }
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IShellItem item);
    static IShellItem ShellItem(string path){
        Guid iid=typeof(IShellItem).GUID;IShellItem item;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out item));return item;
    }
    internal static void Sta(Action action){
        if(Thread.CurrentThread.GetApartmentState()==ApartmentState.STA){action();return;}
        Exception error=null;
        var t=new Thread(new ThreadStart(()=>{try{action();}catch(Exception ex){error=ex;}}));
        t.SetApartmentState(ApartmentState.STA);t.IsBackground=true;t.Start();t.Join();
        if(error!=null)ExceptionDispatchInfo.Capture(error).Throw();
    }
    internal static void Move(Entry entry,Action check){
        Sta(()=>MoveOne(entry,check));
    }
#if QA
    internal static string RestoreFixture=null;
    internal static bool VerifiedReceipt;
#endif
    static void MoveOne(Entry entry,Action check){
        var guard=new Guard{Expected=entry.Full,Verify=check};
#if QA
        guard.Capture=entry.Full==RestoreFixture && Path.GetFileName(entry.Full).StartsWith("DiskTidy-QA-",StringComparison.Ordinal);
#endif
        IFileOperation op=null;IShellItem file=null;
        try{
            op=(IFileOperation)new FileOperation();
            op.SetOperationFlags(Silent|NoConfirmation|NoConfirmMkdir|NoErrorUi|StopOnError|RecycleOnly|NoRecurseLinks);
            file=ShellItem(entry.Full);
            op.DeleteItem(file,guard);
            op.PerformOperations();
            bool aborted;op.GetAnyOperationsAborted(out aborted);
            GC.KeepAlive(guard);
            if(aborted||!guard.Recycled||File.Exists(entry.Full))throw new IOException(guard.Failure!=""?guard.Failure:"Windows 未能回收此文件。");
#if QA
            // Touch only the exact test item returned by the shell, never enumerate or empty the user's recycle bin.
            if(guard.Capture){
                if(guard.Returned==null)throw new Exception("missing real recycle item");
                var dir=ShellItem(entry.Dir);var restore=(IFileOperation)new FileOperation();
                try{
                    restore.SetOperationFlags(Silent|NoConfirmation|NoErrorUi|StopOnError);
                    if(File.Exists(entry.Full))throw new IOException("QA name collision");
                    restore.MoveItem(guard.Returned,dir,entry.Name,IntPtr.Zero);
                    restore.PerformOperations();
                    VerifiedReceipt=File.Exists(entry.Full);
                }finally{Marshal.ReleaseComObject(restore);Marshal.ReleaseComObject(dir);Marshal.ReleaseComObject(guard.Returned);}
            }
#endif
        }catch(COMException ex){
            throw new IOException(guard.Failure!=""?guard.Failure:"Windows 回收操作未完成，已停止。"+ex.ErrorCode.ToString("X8"));
        }finally{
            if(file!=null)Marshal.ReleaseComObject(file);
            if(op!=null)Marshal.ReleaseComObject(op);
        }
    }
}
}
