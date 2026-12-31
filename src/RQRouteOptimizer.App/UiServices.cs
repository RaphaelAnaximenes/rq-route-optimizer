using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using RQ.App.ViewModels;

namespace RQ.App;

public sealed class UiServices(Dispatcher dispatcher, Action openDemo) : IUi
{
    public string? PickFile(string title, string filter)
    {
        // DereferenceLinks = false: o atalho escolhido é guardado como atalho, sem trocar pelo alvo.
        var d = new OpenFileDialog { Title = title, Filter = filter, DereferenceLinks = false, CheckFileExists = true };
        return d.ShowDialog() == true ? d.FileName : null;
    }
    public string? PickFolder(string title) { var d = new OpenFolderDialog { Title = title }; return d.ShowDialog() == true ? d.FolderName : null; }
    public void Copy(string text) { try { Clipboard.SetDataObject(text, true); } catch (System.Runtime.InteropServices.ExternalException) { } }
    public void OpenFolder(string path) => Open(path);
    public void OpenProgram(string path) => Open(path);
    public void OpenDemo() => openDemo();
    public void Post(Action action) => dispatcher.BeginInvoke(action);
    static void Open(string path)
    {
        try { using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Win32Exception) { }
    }
}
