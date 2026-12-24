using Kumo.Cli;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
	e.Cancel = true;
	stop.Cancel();
};

return await KumoCli.RunAsync(args, Console.Out, Console.Error, stop.Token);
