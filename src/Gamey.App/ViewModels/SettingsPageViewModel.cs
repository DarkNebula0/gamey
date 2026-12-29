using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;

namespace Gamey.App.ViewModels;

/// <summary>Settings: the storage folder, Apple's parts, where the recipes come from, and the guided setup.</summary>
public sealed partial class SettingsPageViewModel : ViewModelBase
{
    private readonly ShellViewModel _shell;
    public ShellViewModel Shell => _shell;

    [ObservableProperty] public partial string Source { get; set; } = "";
    [ObservableProperty] public partial string Branch { get; set; } = "";
    [ObservableProperty] public partial bool Changing { get; set; }
    [ObservableProperty] public partial bool Getting { get; set; }
    [ObservableProperty] public partial string SourceProblem { get; set; } = "";
    private string _free = "", _freeOf = "";

    public SettingsPageViewModel(ShellViewModel shell)
    {
        _shell = shell;
    }

    public string StorageName => _shell.Work.DriveName is { } d ? $"External drive “{d}”" : "This Mac";
    public string StorageText => _shell.DriveOff ? "Not connected right now" : _free;
    public string Free => _free;
    public string StoragePath => _shell.Work.Home;
    public string UpdatesTitle => $"Gamey {UpdatesPageViewModel.AppVersion}";
    public string UpdatesText => _shell.Updates.State;
    public IReadOnlyList<ApplePart> Parts => _shell.Setup.Parts;

    public void Update()
    {
        var key = _shell.Work.Home + _shell.DriveOff + _shell.Page + _shell.Game.Item?.Id;   // looked up again whenever the page is opened
        if (key != _freeOf)
        {
            _freeOf = key;
            _free = !_shell.DriveOff && StorageLocation.FreeBytes(_shell.Work.Home) is { } n ? Format.Size(n) + " free" : "";
        }
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand] private void ChangeStorage() => _shell.Setup.ChangeStorage();
    [RelayCommand] private void OpenUpdates() => _shell.Open(Page.Updates);
    [RelayCommand] private void Guide() => _shell.Setup.Begin();
    [RelayCommand] private void OpenParts() => _shell.Setup.OpenParts();
    [RelayCommand] private void OpenBottles() => _shell.OpenBottles?.Invoke();

    // ---------------------------------------------------------------- where the recipes come from

    private (string? Source, string? Branch) Saved => _shell.Work.Settings.Load() is var s ? (s.RecipeSource, s.RecipeBranch) : default;
    public bool OwnSource => RecipeUpdater.IsOwn(Saved.Source) && string.IsNullOrWhiteSpace(Saved.Branch);
    public bool CanChangeSource => !_shell.Updates.OwnFolder;
    public string SourceName => !CanChangeSource ? "Your own folder" : OwnSource ? "Gamey’s own recipes" : UpdatesPageViewModel.ShortSource(Saved.Source);
    public string SourceText => !CanChangeSource ? $"{_shell.Work.RecipesRoot}. Gamey never changes this folder."
        : OwnSource ? UpdatesPageViewModel.ShortSource(null) : $"Branch {(string.IsNullOrWhiteSpace(Saved.Branch) ? RecipeUpdater.DefaultBranch : Saved.Branch)}";
    public string UseLabel => Getting ? "Getting them…" : "Use these recipes";

    partial void OnGettingChanged(bool value) => OnPropertyChanged(nameof(UseLabel));

    [RelayCommand]
    private void ChangeSource()
    {
        Changing = !Changing;
        SourceProblem = "";
        (Source, Branch) = OwnSource ? ("", "") : (UpdatesPageViewModel.ShortSource(Saved.Source), Saved.Branch ?? "");
    }

    [RelayCommand]
    private Task UseSource()
    {
        var branch = string.IsNullOrWhiteSpace(Branch) ? null : Branch.Trim();
        if (string.IsNullOrWhiteSpace(Source)) { SourceProblem = "Enter the address of the repository, like github.com/me/gamey."; return Task.CompletedTask; }
        return Use(RecipeUpdater.IsOwn(Source) ? null : RecipeUpdater.Normalize(Source), branch);
    }

    [RelayCommand] private Task UseOwn() => Use(null, null);

    private async Task Use(string? source, string? branch)
    {
        (Getting, SourceProblem) = (true, "");
        SourceProblem = await _shell.Updates.UseSourceAsync(source, branch) ?? "";
        Getting = false;
        if (SourceProblem.Length == 0) Changing = false;
        Update();
    }
}
