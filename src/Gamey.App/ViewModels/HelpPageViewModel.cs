using CommunityToolkit.Mvvm.Input;

namespace Gamey.App.ViewModels;

public sealed record Question(string Title, string Text);

/// <summary>Help: the introduction and the tour again, and answers to what people ask first.</summary>
public sealed partial class HelpPageViewModel(ShellViewModel shell) : ViewModelBase
{
    public ShellViewModel Shell => shell;

    public IReadOnlyList<Question> Questions { get; } =
    [
        new("How do I get a game?", "Press “Add games” at the top left, pick one and press Install. Gamey prepares it first. Then the big button changes and leads you to the download, and after that it says Play."),
        new("Do I have to buy my games again?", "No. You sign in with the account you own them on, and download them there as on a Windows PC."),
        new("A game doesn’t start, or looks wrong", "Open the game’s page. In the overview there is a list called “If something doesn’t work”. Go through it from top to bottom: the first ones are harmless, and the ones that delete something ask you first."),
        new("It worked yesterday and doesn’t today", "Open the game’s page, then Versions, and pick a version with a lock. That is one somebody played and found good. Your game stays installed."),
        new("Why does the first start take so long?", "Some games prepare their graphics before the first start, so that they run smoothly later. You see a bar while it happens. After that the game starts faster."),
        new("Steam closes when I start a game", "That’s normal. Steam opens again together with the game."),
        new("Can I play with a controller?", "Yes, in most games. Open the game’s page and switch on “Controller”. The first time, Gamey may have to build another game engine for it. Then connect the controller by cable or Bluetooth and start the game. The game treats it as an Xbox controller."),
        new("Can I see how fast a game runs?", "Yes. Open the game’s page and switch on “Performance display”. The next time you start the game, it shows the frames per second in a corner."),
        new("Can I unplug the drive with my games?", "Not while you play or while Gamey is working. Otherwise yes: your games wait, and they are back when you plug it in again."),
        new("My Mac is full", "Open “All games” and sort by size. With “Select” you can remove several games at once. For Steam games, tick the box about the download too; that’s the big part."),
    ];

    public IReadOnlyList<Question> Words { get; } =
    [
        new("Game engine", "The part that lets Windows programs run on your Mac. Gamey builds it here, and games can share it."),
        new("Bottle", "The box a game lives in: a small, separate Windows just for that game."),
        new("Recipe", "Gamey’s instructions for one game. They get better over time; that’s what Updates is for."),
        new("Version", "The settings a game runs with. “Tested” means somebody played the game with exactly these."),
    ];

    [RelayCommand] private void Watch() => shell.Setup.PlayFilm();
    [RelayCommand] private void ShowAround() => shell.Tour.Around();
}
