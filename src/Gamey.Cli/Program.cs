using Gamey.Cli;

return await Cli.RunAsync(new CliContext(args, ConsoleCancel.Token));
