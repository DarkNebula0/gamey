using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.Core.Bottles;

namespace Gamey.App.ViewModels;

public sealed record ProgramRow(ProgramEntry Entry)
{
    public string Name => Entry.Name;
    public string Source => Entry.Pinned ? "Pinned" : Entry.Source;
    public string Detail => Entry.Path + (Entry.Arguments.Length > 0 ? "  " + Entry.Arguments : "");
    public bool CanPin => Entry.Source != "Recipe";
    public string PinLabel => Entry.Pinned ? "Unpin" : "Pin";
}

/// <summary>What can be started in one bottle: the recipe's own program, pinned ones and what is installed. One panel, used in the Library and the Bottles tab.</summary>
public partial class ProgramsViewModel : ViewModelBase
{
    private readonly Func<BottleService> _service;
    private string? _slug;

    public ObservableCollection<ProgramRow> Rows { get; } = new();

    [ObservableProperty] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool HasBottle { get; set; }

    public bool CanAct => HasBottle && !IsBusy;
    partial void OnHasBottleChanged(bool value) => OnPropertyChanged(nameof(CanAct));
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanAct));

    public ProgramsViewModel(Func<BottleService> service) => _service = service;

    /// <summary>Shows the programs of this bottle (null: none). The disk is read off the UI thread.</summary>
    public async Task Bind(string? slug, bool keepMessage = false)
    {
        _slug = slug;
        HasBottle = slug is not null;
        if (!keepMessage) Message = "";
        if (slug is null) { Rows.Clear(); return; }
        try
        {
            var service = _service();
            var entries = await Task.Run(() => service.ProgramsOf(slug));
            if (_slug != slug) return;   // the user moved on while we were reading
            Rows.Clear();
            foreach (var e in entries) Rows.Add(new ProgramRow(e));
            if (!keepMessage && entries.Count == 0) Message = "Nothing found yet. Install something in this bottle, or use “Run .exe…”.";
        }
        catch (BottleException ex) { Message = ex.Message; }
    }

    [RelayCommand]
    public Task Start(ProgramRow? row) => Act(async service =>
    {
        if (row is null) return "";
        var r = await service.StartEntryAsync(_slug!, row.Entry);
        return $"▶ Started {row.Name} (process {r.Pid}). Log: {r.LogFile}";
    });

    [RelayCommand]
    public Task Stop() => Act(async service =>
    {
        await service.StopAsync(_slug!);
        return "■ Closed everything running in this bottle.";
    });

    [RelayCommand]
    public Task TogglePin(ProgramRow? row) => Act(service =>
    {
        if (row is null) return Task.FromResult("");
        if (row.Entry.Pinned) { service.Unpin(_slug!, row.Name); return Task.FromResult($"Unpinned {row.Name}."); }
        service.Pin(_slug!, row.Name, row.Entry.Path, row.Entry.Arguments);
        return Task.FromResult($"📌 Pinned {row.Name}.");
    }, rescan: true);

    [RelayCommand]
    public Task Find() => Act(_ => Task.FromResult("Looked again for installed programs."), rescan: true);

    /// <summary>Runs any .exe from the Mac inside the bottle; pinning it keeps it in the list.</summary>
    public Task RunFile(string macPath, bool pin) => Act(async service =>
    {
        var path = BottleService.WindowsPathOf(macPath);
        var name = Path.GetFileNameWithoutExtension(macPath);
        if (pin) service.Pin(_slug!, name, path);
        var r = await service.StartAsync(_slug!, path, []);
        return $"▶ Started {name} (process {r.Pid}). Log: {r.LogFile}";
    }, rescan: true);

    private async Task Act(Func<BottleService, Task<string>> work, bool rescan = false)
    {
        if (_slug is null) return;
        IsBusy = true;
        try
        {
            var service = _service();
            var message = await Task.Run(() => work(service));
            if (message.Length > 0) Message = message;
            if (rescan) await Bind(_slug, keepMessage: true);
        }
        catch (BottleException ex) { Message = ex.Message; }
        catch (Exception ex) { Message = $"Something went wrong: {ex.Message}"; }
        finally { IsBusy = false; }
    }
}
