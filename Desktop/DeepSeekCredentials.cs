using System.IO;

namespace CoreShift.Desktop;

internal static class DeepSeekCredentials
{
    private const string Variable = "DEEPSEEK_API_KEY";

    internal static string? Read(string startDirectory)
    {
        string? key = Environment.GetEnvironmentVariable(Variable)?.Trim();
        if (string.IsNullOrEmpty(key))
            key = ReadProjectEnv(startDirectory);
        if (string.IsNullOrEmpty(key))
            return null;

        if (key.Any(character => !char.IsAsciiLetterOrDigit(character) && !"-._~+/=".Contains(character)))
            throw new FormatException("Invalid DEEPSEEK_API_KEY format.");
        return key;
    }

    private static string? ReadProjectEnv(string startDirectory)
    {
        // A published app can use .env only when running inside the source checkout.
        for (var directory = new DirectoryInfo(startDirectory); directory is not null; directory = directory.Parent)
        {
            string root = directory.FullName;
            if (!File.Exists(Path.Combine(root, "SmartResourceDispatcher.csproj")) ||
                !File.Exists(Path.Combine(root, "Desktop", "CoreShift.Desktop.csproj")))
                continue;

            try
            {
                foreach (string line in File.ReadLines(Path.Combine(root, ".env")))
                {
                    int separator = line.IndexOf('=');
                    if (separator < 0 || !line.AsSpan(0, separator).Trim().SequenceEqual(Variable.AsSpan()))
                        continue;

                    string value = line[(separator + 1)..].Trim();
                    if (value.Length >= 2 && (value[0] is '\'' or '"') && value[^1] == value[0])
                        value = value[1..^1].Trim();
                    return value;
                }
            }
            catch (FileNotFoundException) { }
            return null;
        }

        return null;
    }
}
