// ComAdapters/PowerPointPathResolver.cs
namespace TaktisLiteDLP.ComAdapters
{
    public sealed class PowerPointPathResolver : IActiveDocPathResolver
    {
        public bool CanHandle(uint pid, string processPathLower)
            => processPathLower.EndsWith("\\powerpnt.exe");

        public bool TryGetActiveDocumentPath(out string fullPath, out string source)
        {
            fullPath = ""; source = "PowerPoint COM";
            try
            {
                if (!ComHelpers.TryGetActiveObject("PowerPoint.Application", out var obj)) return false;
                dynamic app = obj;
                dynamic pres = app?.ActivePresentation;
                if (pres == null) return false;

                fullPath = (string)pres.FullName;
                return !string.IsNullOrWhiteSpace(fullPath);
            }
            catch { return false; }
        }
    }
}
