using System.Security.Cryptography;
using System.Text;

namespace SmartResourceDispatcher.Core;

internal static class FocusSelection
{
    internal static string? Key(string? path) => string.IsNullOrWhiteSpace(path) ? null
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));

    // One executable can own several independent processes. Never guess a role by PID.
    internal static HashSet<int> Match(IEnumerable<string> saved, IEnumerable<(int Pid, string? Key)> running)
    {
        var wanted = saved.ToHashSet(StringComparer.Ordinal);
        return running.Where(item => item.Key is not null && wanted.Contains(item.Key))
            .GroupBy(item => item.Key, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .Select(group => group.First().Pid).ToHashSet();
    }
}
