namespace Gabiru.UI;

public enum UiMode
{
    Message,
    Lock
}

public sealed record UiOptions(
    UiMode Mode,
    string Title,
    string Message,
    int TimeoutSeconds,
    string? StateFilePath)
{
    public static bool TryParse(string[] args, out UiOptions? options, out string error)
    {
        var mode = UiMode.Message;
        var modeExplicit = false;
        var title = "Aviso";
        var message = string.Empty;
        var timeoutSeconds = 0;
        string? stateFile = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "--mode":
                    if (i + 1 >= args.Length)
                    {
                        options = null;
                        error = "Missing value for --mode.";
                        return false;
                    }
                    var modeRaw = args[++i].Trim().ToLowerInvariant();
                    modeExplicit = true;
                    if (modeRaw == "message")
                    {
                        mode = UiMode.Message;
                    }
                    else if (modeRaw == "lock")
                    {
                        mode = UiMode.Lock;
                    }
                    else
                    {
                        options = null;
                        error = $"Invalid mode '{modeRaw}'. Use 'message' or 'lock'.";
                        return false;
                    }
                    break;

                case "--title":
                    if (i + 1 >= args.Length)
                    {
                        options = null;
                        error = "Missing value for --title.";
                        return false;
                    }
                    title = args[++i];
                    break;

                case "--message":
                case "--reason":
                    if (i + 1 >= args.Length)
                    {
                        options = null;
                        error = $"Missing value for {arg}.";
                        return false;
                    }
                    message = args[++i];
                    break;

                case "--timeout":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out timeoutSeconds) || timeoutSeconds < 0)
                    {
                        options = null;
                        error = "Invalid --timeout value; must be a non-negative integer.";
                        return false;
                    }
                    break;

                case "--state-file":
                    if (i + 1 >= args.Length)
                    {
                        options = null;
                        error = "Missing value for --state-file.";
                        return false;
                    }
                    stateFile = args[++i];
                    break;

                default:
                    options = null;
                    error = $"Unknown argument '{arg}'.";
                    return false;
            }
        }

        if (mode == UiMode.Message && string.IsNullOrWhiteSpace(message))
        {
            options = null;
            error = "Message text is required in message mode (--message).";
            return false;
        }

        if (mode == UiMode.Lock)
        {
            if (!modeExplicit)
            {
                mode = UiMode.Lock;
            }
            if (string.IsNullOrWhiteSpace(title) || title == "Aviso")
            {
                title = "Computador Bloqueado";
            }
            if (string.IsNullOrWhiteSpace(message))
            {
                message = "Este computador está bloqueado no momento.";
            }
        }

        options = new UiOptions(mode, title.Trim(), message.Trim(), timeoutSeconds, stateFile);
        error = string.Empty;
        return true;
    }
}
