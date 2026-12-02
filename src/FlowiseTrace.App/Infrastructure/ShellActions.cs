using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using FlowiseTrace.Core;

namespace FlowiseTrace.App.Infrastructure;

/// <summary>Standard Windows actions: default file association, Explorer, default browser, clipboard.</summary>
public static class ShellActions
{
    /// <summary>Opens a file with its Windows file association. Returns an error message or null.</summary>
    public static string? OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            return "The file no longer exists.";
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            return null;
        }
        catch (Win32Exception)
        {
            return "No app is associated with .json files. Use Open folder instead.";
        }
    }

    /// <summary>Opens Explorer at a folder, or at the folder of a file with the file selected.</summary>
    public static string? ShowInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();
                return null;
            }

            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
                return null;
            }

            return "The folder no longer exists.";
        }
        catch (Win32Exception)
        {
            return "Explorer could not be opened.";
        }
    }

    /// <summary>
    /// Opens one of the application's fixed public links (About) in the default browser. Nothing else is accepted.
    /// Returns an error message or null.
    /// </summary>
    public static string? OpenLink(string url)
    {
        if (!AppInfo.IsExternalLink(url))
        {
            return "This link cannot be opened.";
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            return null;
        }
        catch (Win32Exception)
        {
            return "The default browser could not be opened.";
        }
    }

    public static bool CopyText(string text)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(60); // The clipboard is briefly locked by another application.
            }
            catch (ExternalException)
            {
                Thread.Sleep(60);
            }
        }

        return false;
    }

    public static string? ReadClipboardText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            return null;
        }
    }
}
