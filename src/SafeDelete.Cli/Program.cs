using SafeDelete.Cli;

return await App.RunAsync(
    args,
    Environment.GetEnvironmentVariable(App.ConnectionVariable),
    Console.Out,
    Console.Error);
