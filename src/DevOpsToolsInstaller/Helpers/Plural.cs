namespace DevOpsToolsInstaller.Helpers;

/// <summary>Counts with the right noun form: "1 tool", "3 tools".</summary>
public static class Plural
{
    public static string Count(long count, string singular)
        => count == 1 ? $"1 {singular}" : $"{count} {singular}s";
}
