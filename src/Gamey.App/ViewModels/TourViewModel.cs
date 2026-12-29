using CommunityToolkit.Mvvm.Input;

namespace Gamey.App.ViewModels;

/// <summary>One stop of the tour: what the light is on (<see cref="Controls.Spot"/>) and what is said about it.</summary>
public sealed record TourStop(string Target, string Title, string Text);

/// <summary>
/// The short tour through the window: it darkens, a light goes from one thing to the next and says what it is for. It comes once
/// after the setup, once more on the first game's page, and any time from the help page.
/// </summary>
public sealed partial class TourViewModel(ShellViewModel shell) : ViewModelBase
{
    public ShellViewModel Shell => shell;
    private const string App = "app", OneGame = "game";

    private static readonly TourStop
        FirstTile = new("games.first", "Pick your first game", "These are the games Gamey can set up for you. Click one to read about it, or press Install and off you go."),
        Library = new("side.games", "Your games live here", "Every game you add shows up in this list. Click one to open its page."),
        Add = new("side.add", "Want another one?", "This shows all the games that Gamey can set up."),
        Places = new("side.places", "Everything else", "All your games at a glance, Steam, updates and settings. Under Help you find answers, and this tour again."),
        Action = new("game.action", "The big button", "It always shows the next thing to do: Install, Download, Play. When you’re not sure, press this one."),
        Tabs = new("game.tabs", "There if you need it", "Overview has the usual settings and what to do when something doesn’t work. The other two are for the curious.");

    private IReadOnlyList<TourStop> _stops = [];
    private int _at, _way = 1;

    public bool Running => _stops.Count > 0;
    public TourStop? Stop => Running ? _stops[_at] : null;
    public string Title => Stop?.Title ?? "";
    public string Text => Stop?.Text ?? "";
    public IReadOnlyList<Dot> Dots => _stops.Select((_, i) => new Dot(i == _at, "", BackCommand)).ToList();
    public string NextLabel => _at == _stops.Count - 1 ? "Got it" : "Next";
    public bool CanBack => _at > 0;

    /// <summary>For somebody who had Gamey before there was a tour: a small offer instead of a surprise.</summary>
    public bool ShowsOffer => shell is { InApp: true, Loaded: true, DriveOff: false } && !Running && !Seen(App) && !shell.Setup.ShowsCard;

    private bool Seen(string tour) => shell.Work.Memory.Toured.Contains(tour);
    private void Remember(params string[] tours)
    {
        foreach (var t in tours) if (!Seen(t)) shell.Work.Memory.Toured.Add(t);
        shell.Work.Memory.Save();
    }

    /// <summary>After the setup: only the first time.</summary>
    public void First() { if (!Seen(App)) Around(); }

    /// <summary>The first time a game's page opens after the tour, when there was no game to show then.</summary>
    public void OnGame()
    {
        if (Running || !Seen(App) || Seen(OneGame) || shell.DriveOff) return;
        Remember(OneGame);
        Begin([Action, Tabs]);
    }

    [RelayCommand]
    public void Around()
    {
        if (shell.Library.Count > 0 && !shell.DriveOff)
        {
            Remember(App, OneGame);
            shell.OpenLibrary();
            Begin([Library, Action, Tabs, Add, Places]);
        }
        else
        {
            Remember(App);
            shell.AddGames();
            Begin([FirstTile, Library, Places]);
        }
    }

    [RelayCommand]
    private void Decline() { Remember(App, OneGame); shell.ShowAll(); }

    private void Begin(IReadOnlyList<TourStop> stops) { (_stops, _at, _way) = (stops, 0, 1); Changed(); }

    [RelayCommand] private void Next() => Move(1);
    [RelayCommand] private void Back() => Move(-1);
    [RelayCommand] public void Close() { _stops = []; Changed(); }

    /// <summary>The thing isn't on the screen (a small window, another page): on to the one after it.</summary>
    public void Pass() => Move(_way);

    private void Move(int way)
    {
        if (!Running) return;
        _way = way;
        _at += way;
        if (_at < 0) (_at, _way) = (0, 1);
        if (_at >= _stops.Count) _stops = [];
        Changed();
    }

    private void Changed() => shell.ShowAll();

    /// <summary>Called whenever something changed anywhere. The setup covers what the light is on.</summary>
    public void Update()
    {
        if (Running && shell.InSetup) _stops = [];
        OnPropertyChanged(string.Empty);
    }
}
