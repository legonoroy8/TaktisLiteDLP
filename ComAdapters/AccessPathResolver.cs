// ComAdapters/AccessPathResolver.cs
namespace TaktisLiteDLP.ComAdapters
{
    public sealed class AccessPathResolver : IActiveDocPathResolver
    {
        public bool CanHandle(uint pid, string processPathLower)
            => processPathLower.EndsWith("\\msaccess.exe");

        public bool TryGetActiveDocumentPath(out string fullPath, out string source)
        {
            fullPath = ""; source = "Access COM";
            try
            {
                if (!ComHelpers.TryGetActiveObject("Access.Application", out var obj)) return false;
                dynamic app = obj;
                fullPath = (string)(app?.CurrentProject?.FullName ?? "");
                return !string.IsNullOrWhiteSpace(fullPath);
            }
            catch { return false; }
        }
    }
}
