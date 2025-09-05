// ComAdapters/OneNotePathResolver.cs
using System;

namespace TaktisLiteDLP.ComAdapters
{
    public sealed class OneNotePathResolver : IActiveDocPathResolver
    {
        public bool CanHandle(uint pid, string processPathLower)
            => processPathLower.EndsWith("\\onenote.exe");

        public bool TryGetActiveDocumentPath(out string fullPath, out string source)
        {
            fullPath = ""; source = "OneNote COM";
            try
            {
                // PIA or late-bind: OneNote.Application
                if (!ComHelpers.TryGetActiveObject("OneNote.Application", out var obj))
                {
                    // Some installs don't expose via ROT; try create (may launch instance)
                    if (!ComHelpers.TryCreateObject("OneNote.Application", out obj)) return false;
                }
                dynamic app = obj;
                dynamic windows = app?.Windows;
                dynamic win = windows?.CurrentWindow;
                if (win == null) return false;

                string sectionId = (string)win.CurrentSectionId;
                if (string.IsNullOrEmpty(sectionId)) return false;

                string xml = "";
                app.GetHierarchy(sectionId, 4 /*hsSelf*/, out xml); // 4 == OneNote.HierarchyScope.hsSelf
                const string key = " path=\"";
                int i = xml.IndexOf(key, StringComparison.OrdinalIgnoreCase);
                if (i >= 0)
                {
                    int j = xml.IndexOf('"', i + key.Length);
                    if (j > i) fullPath = xml.Substring(i + key.Length, j - (i + key.Length));
                }
                return !string.IsNullOrWhiteSpace(fullPath);
            }
            catch
            {
                // Often cloud notebooks or blocked; no local file path available
                return false;
            }
        }
    }
}
