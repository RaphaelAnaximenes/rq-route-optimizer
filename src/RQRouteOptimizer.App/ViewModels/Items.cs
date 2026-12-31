using System.Windows.Input;
using RQ.Core;

namespace RQ.App.ViewModels;

/// <summary>Serviços da área de trabalho, substituíveis em teste.</summary>
public interface IUi
{
    string? PickFile(string title, string filter);
    string? PickFolder(string title);
    void Copy(string text);
    void OpenFolder(string path);
    void OpenProgram(string path);
    void OpenDemo();
    void Post(Action action);
}

public sealed class StepVm(int number, string title, string initialDetail) : Observable
{
    readonly string subtitle = initialDetail; StepStatus status = StepStatus.Pending; string detail = initialDetail;
    public string Title => title;
    public string Detail { get => detail; private set => Set(ref detail, value); }
    public StepStatus Status { get => status; private set { if (Set(ref status, value)) { Raise(nameof(StatusText)); Raise(nameof(Badge)); } } }
    public string StatusText => StepLabels.Text(status);
    /// <summary>Símbolo além da cor, para não depender só dela.</summary>
    public string Badge => status switch { StepStatus.Verified => "✓", StepStatus.Warning => "!", StepStatus.Failed => "✕", StepStatus.Cancelled => "–", StepStatus.Running => "…", StepStatus.NotApplicable => "–", _ => $"0{number}" };
    public void Update(StepStatus s, string? text) { Status = s; if (!string.IsNullOrEmpty(text)) Detail = text; }
    public void Reset() { Status = StepStatus.Pending; Detail = subtitle; }
}

public sealed class ProfileVm(ConnectionProfile profile, string label, LatencyStats? stats, string note, bool selected, ICommand select, ICommand? remove) : Observable
{
    bool isSelected = selected;
    public ConnectionProfile Profile => profile;
    public string Label => label;
    public string Kind => profile.KindLabel;
    public string Value => stats?.AverageMs is { } v ? v.ToString("0", System.Globalization.CultureInfo.CurrentCulture) : "—";
    public string Note => note;
    public LatencyStats? Stats => stats;
    public bool IsSelected { get => isSelected; set => Set(ref isSelected, value); }
    public ICommand Select => select;
    public ICommand? Remove => remove;
    public string AccessibleName => $"{label}. {Kind}. {(stats?.AverageMs is null ? "Sem medição" : $"Média {Value} milissegundos")}.";
}

public sealed record DialogOption(string Label, bool Primary, ICommand Command);

/// <summary>Painel sobreposto. Só um fica visível; os demais esperam na pilha.</summary>
public abstract class OverlayVm : Observable { public abstract void Dismiss(); }

public sealed class DialogVm : OverlayVm
{
    readonly TaskCompletionSource<string> source = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Title { get; }
    public string Body { get; }
    public IReadOnlyList<DialogOption> Options { get; }
    public Task<string> Answer => source.Task;
    public DialogVm(string title, string body, IEnumerable<ConsentOption> options)
    {
        Title = title; Body = body;
        Options = [.. options.Select(o => new DialogOption(o.Label, o.Primary, new RelayCommand(() => source.TrySetResult(o.Id))))];
    }
    /// <summary>Fechar ou apertar Esc equivale a cancelar.</summary>
    public override void Dismiss() => source.TrySetResult("cancel");
}

public sealed record HopVm(string Number, string Address, string Scope, string Rtt, string Location);
public sealed record EndpointVm(EndpointCandidate Candidate, string Text, string Reason, bool IsCurrent);
public sealed record HistoryVm(SessionReport Report, string When, string Mode, string Outcome, string Connection, string Average);
public sealed record ScenarioVm(string Role, string Profile, string Average, string Median, string P95, string Jitter, string Failures, string Samples, string Validity);
public sealed record ComparisonVm(ComparisonResult Result, string When, string Profile, string Verdict);
