using SafeDelete.Cli;

// Ctrl+C no cierra el programa de golpe: cancela de forma ordenada para que se borre la copia.
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

return await App.RunAsync(
    args,
    Environment.GetEnvironmentVariable(App.ConnectionVariable),
    Console.Out,
    Console.Error,
    cancellation.Token);
