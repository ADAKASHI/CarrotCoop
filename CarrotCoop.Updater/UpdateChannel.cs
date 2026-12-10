using System;

namespace CarrotCoop.Updater;

internal static class UpdateChannel
{
    internal const string DefaultRepository = "ADAKASHI/CarrotCoop";
    private const string LegacyRepository = "kaesoclarus/CarrotCoop";

    internal static string NormalizeRepository(string configured)
    {
        var repo = (configured ?? "").Trim();
        return repo.Length == 0 || string.Equals(repo, LegacyRepository, StringComparison.OrdinalIgnoreCase)
            ? DefaultRepository
            : repo;
    }
}
