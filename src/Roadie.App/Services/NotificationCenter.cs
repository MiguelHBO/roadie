using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Roadie.App.Services;

public enum NoticeKind { Info, Success, Warning, Error }

public sealed record NoticeAction(string Label, IRelayCommand Command);

public sealed partial class Notice : ObservableObject
{
    public Notice(string text, NoticeKind kind) { Text = text; Kind = kind; }

    public string Text { get; }
    public NoticeKind Kind { get; }
    public List<NoticeAction> Actions { get; } = [];
    public IRelayCommand? DismissCommand { get; set; }

    public string Glyph => Kind switch
    {
        NoticeKind.Success => "\uE73E",
        NoticeKind.Warning => "\uE7BA",
        NoticeKind.Error => "\uE783",
        _ => "\uE946",
    };
}

/// <summary>Avisos na faixa inferior da janela (fora da área do navegador, que fica por cima de tudo).</summary>
public sealed class NotificationCenter
{
    private const int MaxVisible = 4;

    public ObservableCollection<Notice> Items { get; } = [];

    public Notice Show(string text, NoticeKind kind = NoticeKind.Info, params (string Label, Action Run)[] actions)
    {
        var notice = new Notice(text, kind);
        notice.DismissCommand = new RelayCommand(() => Items.Remove(notice));
        foreach (var (label, run) in actions)
            notice.Actions.Add(new NoticeAction(label, new RelayCommand(() => { Items.Remove(notice); run(); })));

        Ui.Post(() =>
        {
            Items.Insert(0, notice);
            while (Items.Count > MaxVisible) Items.RemoveAt(Items.Count - 1);
            // Sucessos e informações sem pergunta somem sozinhos; alertas, erros e perguntas ficam até o usuário agir.
            if (kind == NoticeKind.Success || (kind == NoticeKind.Info && actions.Length == 0))
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                timer.Tick += (_, _) => { timer.Stop(); Items.Remove(notice); };
                timer.Start();
            }
        });
        return notice;
    }
}
