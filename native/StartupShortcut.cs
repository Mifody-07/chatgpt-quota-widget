using System;
using System.IO;
using System.Runtime.InteropServices;

internal sealed class StartupShortcut(string folder, string executable)
{
    const string FileName = "QuotaPanel.lnk";

    // Read the actual Startup folder instead of trusting a saved checkbox.
    // Recognize shortcuts created by hand, including renamed ones.
    public bool Enabled => Find().Length > 0;

    string Find()
    {
        if (string.IsNullOrEmpty(folder)) throw new IOException("Не найдена папка автозагрузки.");
        if (!Directory.Exists(folder)) return "";
        foreach (string path in Directory.EnumerateFiles(folder, "*.lnk"))
        {
            string target;
            try { target = Shortcut(path, false); }
            catch (COMException) { continue; }
            if (string.Equals(target, executable, StringComparison.OrdinalIgnoreCase)) return path;
        }
        return "";
    }

    public void SetEnabled(bool enable)
    {
        string current = Find();
        if (!enable)
        {
            if (current.Length > 0) File.Delete(current);
            return;
        }
        if (current.Length > 0) return;
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, FileName);
        if (File.Exists(path))
            throw new IOException("Ярлык QuotaPanel.lnk уже указывает на другую программу. Проверь папку shell:startup.");
        Shortcut(path, true);
    }

    string Shortcut(string path, bool create)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ??
            throw new IOException("Windows Script Host недоступен.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            try
            {
                if (create)
                {
                    link.TargetPath = executable;
                    link.WorkingDirectory = Path.GetDirectoryName(executable);
                    link.Description = "ChatGPT Quota Widget";
                    link.Save();
                }
                return link.TargetPath;
            }
            finally { Marshal.ReleaseComObject(link); }
        }
        finally { Marshal.ReleaseComObject(shell); }
    }
}
