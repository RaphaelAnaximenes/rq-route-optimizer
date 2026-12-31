using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace RQ.App.ViewModels;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Raise(name); return true;
    }
}

public sealed class RelayCommand(Action<object?> run, Func<bool>? can = null) : ICommand
{
    public RelayCommand(Action run, Func<bool>? can = null) : this(_ => run(), can) { }
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? p) => can?.Invoke() ?? true;
    public void Execute(object? p) { if (CanExecute(p)) run(p); }
}

/// <summary>Ignora cliques repetidos enquanto executa e nunca perde uma exceção.</summary>
public sealed class AsyncCommand(Func<object?, Task> run, Action<Exception> onError, Func<bool>? can = null) : ICommand
{
    public AsyncCommand(Func<Task> run, Action<Exception> onError, Func<bool>? can = null) : this(_ => run(), onError, can) { }
    bool running;
    public Task Completion { get; private set; } = Task.CompletedTask;
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? p) => !running && (can?.Invoke() ?? true);
    public void Execute(object? p) { if (CanExecute(p)) Completion = RunAsync(p); }
    async Task RunAsync(object? p)
    {
        running = true; CommandManager.InvalidateRequerySuggested();
        try { await run(p); }
        catch (OperationCanceledException) { }
        catch (Exception e) { onError(e); }
        finally { running = false; CommandManager.InvalidateRequerySuggested(); }
    }
}
