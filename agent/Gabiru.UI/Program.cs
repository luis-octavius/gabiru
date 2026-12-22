using Gabiru.UI;

if (!UiOptions.TryParse(args, out var options, out var error) || options is null)
{
    Console.Error.WriteLine($"ERROR: {error}");
    Environment.ExitCode = 1;
    return;
}

if (OperatingSystem.IsWindows())
{
    NativeWindow.Run(options);
}
else
{
    Console.WriteLine($"[SIMULATED UI] mode={options.Mode} title=\"{options.Title}\" message=\"{options.Message}\" timeout={options.TimeoutSeconds}");
}
