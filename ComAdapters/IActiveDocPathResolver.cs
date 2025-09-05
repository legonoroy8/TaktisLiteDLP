using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace TaktisLiteDLP.ComAdapters
{
    public interface IActiveDocPathResolver
    {
        // Identify applicability by process path/name (lowercase) and pid if you need it.
        bool CanHandle(uint pid, string processPathLower);

        // Try to return a full filesystem path for the active document.
        // Return true only when you have a usable full local path.
        bool TryGetActiveDocumentPath(out string fullPath, out string source);
    }

    public static class ComHelpers
    {
        [DllImport("oleaut32.dll")]
        private static extern int GetActiveObject(ref Guid rclsid, IntPtr pvReserved, [MarshalAs(UnmanagedType.IUnknown)] out object ppunk);

        [DllImport("ole32.dll")]
        private static extern int CLSIDFromProgID([MarshalAs(UnmanagedType.LPWStr)] string lpszProgID, out Guid lpclsid);

        public static bool TryGetActiveObject(string progId, out object obj)
        {
            obj = null!;
            try
            {
                if (CLSIDFromProgID(progId, out Guid clsid) != 0)
                    return false;

                if (GetActiveObject(ref clsid, IntPtr.Zero, out obj) != 0)
                    return false;

                return obj != null;
            }
            catch { obj = null!; return false; }
        }

        public static bool TryCreateObject(string progId, out object obj)
        {
            try
            {
                var t = Type.GetTypeFromProgID(progId, throwOnError: false);
                if (t == null) { obj = null!; return false; }
                obj = Activator.CreateInstance(t)!;
                return true;
            }
            catch { obj = null!; return false; }
        }

        public static string NormalizeFileUrlToPath(string fileUrl)
        {
            if (string.IsNullOrWhiteSpace(fileUrl)) return "";
            if (fileUrl.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(fileUrl).Replace("file:///", "").Replace('/', '\\');
            // UNC style: file://server/share/...
            if (fileUrl.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(fileUrl.Substring("file://".Length)).Replace('/', '\\');
            return fileUrl;
        }
    }
}
