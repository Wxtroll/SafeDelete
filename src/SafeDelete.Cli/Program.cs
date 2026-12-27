using SafeDelete.Cli;

return await App.RunAsync(
    Environment.GetEnvironmentVariable(App.ConnectionVariable),
    Console.Out,
    Console.Error);
