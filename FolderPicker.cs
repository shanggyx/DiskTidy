using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DiskTidy {
// Use the Windows Shell folder picker on .NET Framework without adding a runtime.
internal static class FolderPicker {
    [Flags] enum Options:uint {
        NoChangeDir=0x8, PickFolders=0x20, ForceFileSystem=0x40,
        PathMustExist=0x800, DontAddToRecent=0x02000000
    }
    const int Cancelled=unchecked((int)0x800704C7);
    const uint FileSystemPath=0x80058000; // SIGDN_FILESYSPATH
    [ComImport,Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    class FileOpenDialog {}
    // Preserve the order of the COM methods, including those not called here.
    [ComImport,Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(uint count,IntPtr filters);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr sink,out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(Options flags);
        void GetOptions(out Options flags);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)]string name);
        void GetFileName(out IntPtr name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)]string label);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)]string label);
        void GetResult(out IShellItem item);
        void AddPlace(IShellItem item,int placement);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)]string value);
        void Close(int hr);
        void SetClientGuid(ref Guid id);
    }
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem {
        void BindToHandler(IntPtr context,ref Guid handler,ref Guid iid,out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint kind,out IntPtr value);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IShellItem item);

    static string StartAt(string text){
        try{
            string path=Store.Local((text??"").Trim().Trim('"'));
            if(Directory.Exists(path))return path;
            string parent=Path.GetDirectoryName(path);
            if(!String.IsNullOrEmpty(parent)&&Directory.Exists(parent))return parent;
        }catch(IOException){}catch(ArgumentException){}catch(NotSupportedException){}
        return "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"; // This PC
    }
    internal static string Choose(Window owner,string text,string title){
        IntPtr window=owner==null?IntPtr.Zero:new WindowInteropHelper(owner).Handle;
        if(window==IntPtr.Zero || !owner.IsVisible)throw new InvalidOperationException("请在拾空窗口中选择文件夹。");
        IFileDialog dlg=(IFileDialog)new FileOpenDialog();
        IShellItem initial=null,result=null;
        try{
            Options flags;dlg.GetOptions(out flags);
            dlg.SetOptions(flags|Options.PickFolders|Options.ForceFileSystem|Options.PathMustExist|
                           Options.NoChangeDir|Options.DontAddToRecent);
#if QA
            Guid id=new Guid("D8EDF2B4-1B4F-4BDF-BEC6-31B1D334CF86");
#else
            Guid id=new Guid("9DBBFD68-3877-4166-BFE4-819DF8FA1F3E");
#endif
            dlg.SetClientGuid(ref id);
            dlg.SetTitle(title);dlg.SetOkButtonLabel("选择文件夹");
            Guid iid=typeof(IShellItem).GUID;
            if(SHCreateItemFromParsingName(StartAt(text),IntPtr.Zero,ref iid,out initial)>=0 && initial!=null){
                try{dlg.SetFolder(initial);}catch(COMException){} // A folder can disappear while picking.
            }
            int hr;
            ComponentDispatcher.PushModal();
            try{hr=dlg.Show(window);}finally{ComponentDispatcher.PopModal();}
            if(hr==Cancelled)return null;
            Marshal.ThrowExceptionForHR(hr);
            dlg.GetResult(out result);
            IntPtr ptr;result.GetDisplayName(FileSystemPath,out ptr);
            try{return Marshal.PtrToStringUni(ptr);}finally{Marshal.FreeCoTaskMem(ptr);}
        }finally{
            if(result!=null)Marshal.ReleaseComObject(result);
            if(initial!=null)Marshal.ReleaseComObject(initial);
            Marshal.ReleaseComObject(dlg);
        }
    }
}

public partial class View {
    bool pickingFolder,scanPrompt;
    static string DirectoryPath(string text){
        var path=Store.Local((text??"").Trim().Trim('"'));
        if(!Directory.Exists(path))throw new IOException("找不到这个文件夹或没有访问权限，请重新选择。");
        return path;
    }
    void FolderError(string message){
        Txt("FolderError").Text=message;
        Show("FolderError",!String.IsNullOrEmpty(message));
    }
    void Browse(bool scan){
        if(pickingFolder || Busy || (scan ? !scanPrompt || approved==null : approved!=null || page!=4 || tab!=2))return;
        pickingFolder=true;
        var box=Box(scan?"Input":"ReportRoot");
        try{
            string choice=FolderPicker.Choose(Window.GetWindow(Root),box.Text,scan?"选择扫描目录":"选择 WinDirStat 联动目录");
            if(choice==null)return;
            box.Text=DirectoryPath(choice);
            box.CaretIndex=box.Text.Length;
            box.ToolTip=box.Text;
            if(scan)FolderError("");
            else Tell("已选择联动目录，点击「保存设置」后生效。");
        }catch(Exception ex){
            string msg=ex is IOException?ex.Message:"无法选择文件夹，请重试或手动输入本机路径。";
            if(scan)FolderError(msg);else Tell(msg,true);
        }finally{
            pickingFolder=false;box.Focus();
        }
    }
    void WireFolders(){
        Btn("BrowseScan").Click+=(s,e)=>Browse(true);
        Btn("BrowseRule").Click+=(s,e)=>Browse(false);
        Box("ReportRoot").TextChanged+=(s,e)=>Box("ReportRoot").ToolTip=Box("ReportRoot").Text;
        Box("Input").TextChanged+=(s,e)=>{
            if(scanPrompt)FolderError("");
            Box("Input").ToolTip=scanPrompt?Box("Input").Text:null;
            Btn("OK").IsEnabled=CanApprove();
        };
    }
}
}
