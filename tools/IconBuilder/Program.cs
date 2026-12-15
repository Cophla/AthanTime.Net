try
{
    bool check = false;
    string? output = null;
    for (int index = 0; index < args.Length; index++)
    {
        switch (args[index].ToLowerInvariant())
        {
            case "--help":
                Console.WriteLine("Usage: dotnet run --project tools/IconBuilder -c Release -- [--check] [--output DIRECTORY]");
                Console.WriteLine("Generates PNG/ICO from the master and small SVGs. --check verifies without writing; --output stages a preview.");
                return 0;
            case "--check": check = true; break;
            case "--output" when index + 1 < args.Length: output = args[++index]; break;
            default: throw new ArgumentException($"Unknown or incomplete option: {args[index]}");
        }
    }

    var repository = new DirectoryInfo(AppContext.BaseDirectory);
    while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "AthanTime.Net.slnx")))
        repository = repository.Parent;
    if (repository is null) throw new DirectoryNotFoundException("Run IconBuilder from a repository checkout.");

    string assets = Path.Combine(repository.FullName, "AthanTime.Net", "Assets");
    output = output is null ? assets : Path.GetFullPath(output);
    return new IconExporter(Console.Out).Export(assets, output, check);
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
