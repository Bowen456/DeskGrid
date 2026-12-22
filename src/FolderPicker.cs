using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DeskOrganizer
{
    internal static class FolderPicker
    {
        [ComImport, Guid("dc1c5a9c-e88a-4dde-a5a1-60f82a20aef7")]
        private class FileOpenDialog { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem folder);
            void SetFolder(IShellItem folder);
            void GetFolder(out IShellItem folder);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string value);
            void GetFileName(out IntPtr value);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string value);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string value);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string value);
            void GetResult(out IShellItem result);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr bindingContext, ref Guid handler, ref Guid iid, out IntPtr value);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint format, out IntPtr value);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

        public static string Choose(IntPtr owner, string title, string current)
        {
            var dialog = (IFileDialog)new FileOpenDialog();
            try
            {
                const uint pickFolders = 0x20;
                const uint forceFileSystem = 0x40;
                const uint pathMustExist = 0x800;
                const uint noChangeDir = 0x8;
                const uint dontAddToRecent = 0x2000000;
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | pickFolders | forceFileSystem | pathMustExist | noChangeDir | dontAddToRecent);
                dialog.SetTitle(title);
                dialog.SetOkButtonLabel("选择文件夹");
                if (Directory.Exists(current))
                {
                    Guid iid = typeof(IShellItem).GUID;
                    IShellItem initial;
                    if (SHCreateItemFromParsingName(current, IntPtr.Zero, ref iid, out initial) >= 0)
                    {
                        try { dialog.SetFolder(initial); }
                        finally { Marshal.ReleaseComObject(initial); }
                    }
                }
                int result = dialog.Show(owner);
                if (result == unchecked((int)0x800704C7)) return null;
                Marshal.ThrowExceptionForHR(result);

                IShellItem folder;
                dialog.GetResult(out folder);
                try
                {
                    IntPtr text;
                    folder.GetDisplayName(0x80058000, out text);
                    try { return Marshal.PtrToStringUni(text); }
                    finally { Marshal.FreeCoTaskMem(text); }
                }
                finally { Marshal.ReleaseComObject(folder); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }
    }
}
