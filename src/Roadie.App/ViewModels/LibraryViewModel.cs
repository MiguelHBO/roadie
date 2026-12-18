using System.Globalization;
using System.Text;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Roadie.App.Services;
using Roadie.Core.Library;
using Roadie.Sync;

namespace Roadie.App.ViewModels;

/// <summary>Uma unidade da biblioteca na lista (pasta, .sng ou pacote CON).</summary>
public sealed partial class SongItem : ObservableObject
{
    public SongItem(SongRecord song, PermissionStatus sharing, bool probableDuplicate)
    {
        Song = song;
        _sharing = sharing;
        IsProbableDuplicate = probableDuplicate;
        SearchText = Fold(string.Join(' ',
            new[] { song.Title, song.Artist, song.Album, song.Charter, song.Genre, System.IO.Path.GetFileName(song.Path) }
                .Concat(song.PackSongs.SelectMany(p => new[] { p.Title, p.Artist, p.Charter }))
                .Where(t => !string.IsNullOrWhiteSpace(t))));
    }

    public SongRecord Song { get; }
    public long Id => Song.Id;
    public string Title => Song.DisplayTitle;
    public string Artist => Song.Artist ?? (Song.SongCount > 1 ? "Vários artistas" : "—");
    public string? Album => Song.Album;
    public string? Charter => Song.Charter;
    public string? Genre => Song.Genre;
    public string Year => Song.Year?.ToString(CultureInfo.InvariantCulture) ?? "";
    public string Format => Song.FormatLabel;
    public string Origin => Song.OriginLabel;
    public string? CoverPath => Song.CoverPath;
    public string Path => Song.Path;
    public string Size => Ui.Bytes(Song.TotalBytes);
    public string Length => Song.LengthMs is long ms && ms > 0 ? TimeSpan.FromMilliseconds(ms).ToString(ms >= 3_600_000 ? @"h\:mm\:ss" : @"m\:ss") : "";
    public string Installed => Song.InstalledAt?.ToLocalTime().ToString("dd/MM/yyyy HH:mm") ?? "";
    public bool IsRejected => Song.YargStatus == "rejected";
    public bool IsProbableDuplicate { get; }
    public string? OriginUrl => Song.OriginUrl;
    public bool HasOriginUrl => !string.IsNullOrWhiteSpace(Song.OriginUrl);
    public IReadOnlyList<string> PackSongs => Song.PackSongs.Select(p => $"{p.Title ?? "?"} — {p.Artist ?? "?"}").ToList();

    public string StatusLabel => !Song.IsValid ? "Com problema" : IsRejected ? "Rejeitada pelo YARG" : IsProbableDuplicate ? "Duplicata provável" : "OK";

    /// <summary>ok, warn ou error (cor do estado).</summary>
    public string StatusKind => !Song.IsValid || IsRejected ? "error" : IsProbableDuplicate ? "warn" : "ok";

    public string? Problem => Song.Problem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SharingLabel), nameof(IsShared))]
    private PermissionStatus _sharing;

    public bool IsShared => Sharing == PermissionStatus.Authorized;

    public string SharingLabel => Sharing switch
    {
        PermissionStatus.Authorized => "Compartilhada com a sala",
        PermissionStatus.Denied => "Não compartilhada",
        PermissionStatus.Revoked => "Compartilhamento revogado",
        _ => "Ainda não avaliada para a sala",
    };

    public string SearchText { get; }

    /// <summary>Minúsculas e sem acentos, para a busca achar "Legião" digitando "legiao".</summary>
    public static string Fold(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }
}

public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Action _reloadSoon;
    private readonly Action _refilterSoon;
    private string[] _terms = [];

    public LibraryViewModel(MainViewModel main)
    {
        _main = main;
        _reloadSoon = Ui.Debounce(TimeSpan.FromMilliseconds(600), () => _ = ReloadAsync());
        _refilterSoon = Ui.Debounce(TimeSpan.FromMilliseconds(250), () => View?.Refresh());
        Services.Library.Changed += _reloadSoon;
        Services.Sharing.Changed += _reloadSoon;
        _ = ReloadAsync();
    }

    private AppServices Services => _main.Services;

    [ObservableProperty] private ListCollectionView? _view;
    [ObservableProperty] private IReadOnlyList<SongItem> _recent = [];
    [ObservableProperty] private int _totalCount;
    [ObservableProperty] private string _summary = "Carregando…";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _busyText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private SongItem? _selected;

    public bool HasSelection => Selected is not null;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _originFilter = "Todas";
    [ObservableProperty] private string _formatFilter = "Todos";
    [ObservableProperty] private string _statusFilter = "Todos";

    public IReadOnlyList<string> OriginFilters { get; } = ["Todas", "RhythmVerse", "Amigos", "Importadas", "Já existentes"];
    public IReadOnlyList<string> FormatFilters { get; } = ["Todos", "Pasta", "SNG", "CON", "ex-CON"];
    public IReadOnlyList<string> StatusFilters { get; } =
        ["Todos", "OK", "Rejeitadas pelo YARG", "Com problema", "Duplicatas prováveis", "Compartilhadas na sala"];

    partial void OnSearchChanged(string value)
    {
        _terms = SongItem.Fold(value).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _refilterSoon();
    }

    partial void OnOriginFilterChanged(string value) => View?.Refresh();
    partial void OnFormatFilterChanged(string value) => View?.Refresh();
    partial void OnStatusFilterChanged(string value) => View?.Refresh();

    private bool Matches(object o)
    {
        var s = (SongItem)o;
        if (_terms.Length > 0 && !_terms.All(t => s.SearchText.Contains(t, StringComparison.Ordinal))) return false;
        if (OriginFilter != "Todas")
        {
            var origin = s.Song.Origin switch
            {
                SongOrigin.RhythmVerse => "RhythmVerse",
                SongOrigin.Peer => "Amigos",
                SongOrigin.Import => "Importadas",
                _ => "Já existentes",
            };
            if (origin != OriginFilter) return false;
        }
        if (FormatFilter != "Todos" && s.Format != FormatFilter) return false;
        return StatusFilter switch
        {
            "OK" => s.StatusKind == "ok",
            "Rejeitadas pelo YARG" => s.IsRejected,
            "Com problema" => !s.Song.IsValid,
            "Duplicatas prováveis" => s.IsProbableDuplicate,
            "Compartilhadas na sala" => s.IsShared,
            _ => true,
        };
    }

    public async Task ReloadAsync()
    {
        try
        {
            var (items, duplicates) = await Task.Run(() =>
            {
                var songs = Services.Library.GetAll();
                var permissions = Services.Sharing.GetAll();
                var duplicateKeys = songs.Where(s => s.LogicalKey is not null)
                    .GroupBy(s => s.LogicalKey!).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
                var list = songs
                    .OrderBy(s => s.Artist ?? "\uffff", StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(s => s.Title ?? s.Path, StringComparer.CurrentCultureIgnoreCase)
                    .Select(s => new SongItem(s, permissions.GetValueOrDefault(s.ContentId),
                        s.LogicalKey is not null && duplicateKeys.Contains(s.LogicalKey)))
                    .ToList();
                return (list, duplicateKeys.Count);
            });

            var selectedId = Selected?.Id;
            View = new ListCollectionView(items) { Filter = Matches };
            Selected = selectedId is null ? null : items.FirstOrDefault(i => i.Id == selectedId);
            TotalCount = items.Sum(i => Math.Max(1, i.Song.SongCount));
            Recent = items.Where(i => i.Song.InstalledAt is not null).OrderByDescending(i => i.Song.InstalledAt).Take(12).ToList();

            int rejected = items.Count(i => i.IsRejected);
            int problems = items.Count(i => !i.Song.IsValid);
            var parts = new List<string> { TotalCount == 1 ? "1 música" : $"{TotalCount:N0} músicas" };
            if (items.Count != TotalCount) parts.Add($"{items.Count:N0} itens (pacotes contam como um)");
            if (duplicates > 0) parts.Add($"{duplicates} duplicata(s) provável(is)");
            if (rejected > 0) parts.Add($"{rejected} rejeitada(s) pelo YARG");
            if (problems > 0) parts.Add($"{problems} com problema");
            Summary = string.Join(" · ", parts);
            _main.Home.Refresh();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha ao carregar a biblioteca");
            Summary = "Não foi possível carregar a biblioteca: " + ex.Message;
        }
    }

    // ------------------------------------------------------------ ações

    [RelayCommand]
    private Task Rescan() => RescanAsync(quiet: false);

    public async Task RescanAsync(bool quiet)
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyText = "Verificando a biblioteca…";
        try
        {
            var roots = Services.LibraryRoots();
            var progress = new Progress<string>(text => BusyText = "Verificando: " + text);
            var report = await Task.Run(() => Services.Library.Scan(roots, progress));
            await Task.Run(Services.ApplyBadSongs);
            if (!quiet || report.Indexed > 0 || report.Removed > 0)
                _main.Notices.Show(
                    $"Biblioteca verificada: {report.Found} itens, {report.Indexed} novos ou alterados, {report.Removed} removidos"
                    + (report.Invalid > 0 ? $", {report.Invalid} com problema." : "."),
                    NoticeKind.Success);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha ao verificar a biblioteca");
            _main.Notices.Show("Falha ao verificar a biblioteca: " + ex.Message, NoticeKind.Error);
        }
        finally
        {
            IsBusy = false;
            BusyText = null;
            await ReloadAsync();
        }
    }

    [RelayCommand]
    private async Task ReadBadSongs()
    {
        if (Services.YargData is null)
        {
            _main.Notices.Show("A pasta de dados do YARG não foi encontrada. Abra o YARG ao menos uma vez.", NoticeKind.Warning);
            return;
        }
        int marked = await Task.Run(Services.ApplyBadSongs);
        _main.Notices.Show(marked == 0
            ? "Nenhuma música da biblioteca está na lista de rejeitadas do YARG."
            : $"{marked} música(s) rejeitada(s) pelo YARG. Use o filtro \"Rejeitadas pelo YARG\" para vê-las.",
            marked == 0 ? NoticeKind.Success : NoticeKind.Warning);
    }

    [RelayCommand]
    private void Import() => _main.Installs.ImportFilesCommand.Execute(null);

    [RelayCommand]
    private void OpenFolder() => Shell.OpenFolder(Selected?.Path);

    [RelayCommand]
    private void OpenOrigin()
    {
        if (Selected?.OriginUrl is not { } url) return;
        _main.Store.Navigate(url);
        _main.Section = Section.Store;
    }

    [RelayCommand]
    private void ToggleShare()
    {
        if (Selected is not { } song) return;
        if (song.IsShared)
        {
            Services.Sharing.Revoke([song.Song.ContentId]);
            song.Sharing = PermissionStatus.Revoked;
            return;
        }
        var s = Services.Settings.Current;
        bool eligible = s.LibraryRoot is not null && LibraryService.IsUnder(song.Path, s.LibraryRoot)
                        || s.IncludeExternalRootsInSync;
        if (!eligible)
        {
            _main.Notices.Show("Esta música está numa pasta externa. Ative \"Incluir pastas externas no Sync\" em Configurações → Sala para poder compartilhá-la.",
                NoticeKind.Warning);
            return;
        }
        Services.Sharing.Authorize([song.Song.ContentId]);
        song.Sharing = PermissionStatus.Authorized;
    }

    [RelayCommand]
    private void Remove()
    {
        if (Selected is not { } song) return;
        if (!Ui.Confirm($"Mover \"{song.Title}\" para a Lixeira do Windows?\n\n{song.Path}", "Remover música")) return;
        try
        {
            Services.Library.Remove(song.Song, Services.Trash);
            Selected = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            _main.Notices.Show($"Não foi possível remover: {ex.Message}", NoticeKind.Error);
        }
    }
}
