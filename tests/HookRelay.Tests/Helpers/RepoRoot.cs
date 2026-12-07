namespace HookRelay.Tests.Helpers;

public static class RepoRoot
{
    public static string Path { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(System.IO.Path.Combine(dir.FullName, "HookRelay.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("HookRelay.slnx not found above " + AppContext.BaseDirectory);
    }
}
