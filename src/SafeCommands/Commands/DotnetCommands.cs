using SafeCommands.Infrastructure.Ports;
using SafeCommands.Registry;
using SafeCommands.Safety;
using SafeCommands.Sugar;

namespace SafeCommands.Commands;

static class DotnetCommands
{
    public static void Register(List<CommandDefinition> commands)
    {
        commands.AddRange([
            // Read-only
            new("dotnet", "list-package", "List NuGet packages", "safe dotnet list-package [<project>]", SafetyLevel.ReadOnly, RunListPackage),
            new("dotnet", "list-reference", "List project references", "safe dotnet list-reference [<project>]", SafetyLevel.ReadOnly, RunListReference),
            new("dotnet", "tool-list", "List installed tools", "safe dotnet tool-list", SafetyLevel.ReadOnly, RunToolList),
            new("dotnet", "info", "Show .NET SDK info", "safe dotnet info", SafetyLevel.ReadOnly, RunInfo),
            new("dotnet", "sln-list", "List solution projects", "safe dotnet sln-list [<solution>]", SafetyLevel.ReadOnly, RunSlnList),

            // Safe writes
            new("dotnet", "build", "Build project", "safe dotnet build [<project>] [-c <config>]", SafetyLevel.SafeWrite, RunBuild)
                { Policy = MsBuildPolicy() },
            new("dotnet", "test", "Run tests", "safe dotnet test [<project>] [--filter <expr>]", SafetyLevel.SafeWrite, RunTest)
                { Policy = MsBuildPolicy(isTest: true) },
            new("dotnet", "restore", "Restore NuGet packages", "safe dotnet restore [<project>]", SafetyLevel.SafeWrite, RunRestore)
                { Policy = MsBuildPolicy() },
            new("dotnet", "run", "Run project", "safe dotnet run [<project>]", SafetyLevel.SafeWrite, RunRun)
                { Policy = MsBuildPolicy() },
            new("dotnet", "clean", "Clean build output", "safe dotnet clean [<project>]", SafetyLevel.SafeWrite, RunClean)
                { Policy = MsBuildPolicy() },
            new("dotnet", "publish", "Publish project", "safe dotnet publish [<project>]", SafetyLevel.SafeWrite, RunPublish)
                { Policy = MsBuildPolicy() },
            new("dotnet", "format", "Format code", "safe dotnet format [<project>]", SafetyLevel.SafeWrite, RunFormat),
            new("dotnet", "watch", "Watch mode", "safe dotnet watch [run|test|build] [options]", SafetyLevel.SafeWrite, RunWatch)
                { Policy = MsBuildPolicy().AllowOnlyFirstArg(WatchCommands, "dotnet watch command") },
            new("dotnet", "tool-install", "Install a global tool (runs arbitrary code!)", "safe dotnet tool-install <tool>", SafetyLevel.CheckedWrite, RunToolInstall)
                { MinArgs = 1 },
            new("dotnet", "add-package", "Add NuGet package (may run MSBuild targets)", "safe dotnet add-package <package> [--version <ver>]", SafetyLevel.CheckedWrite, RunAddPackage)
                { MinArgs = 1 },
            new("dotnet", "add-reference", "Add project reference", "safe dotnet add-reference <project>", SafetyLevel.SafeWrite, RunAddReference)
                { MinArgs = 1 },
            new("dotnet", "new", "Create from template", "safe dotnet new <template> [args...]", SafetyLevel.SafeWrite, RunNew)
                { Policy = Policy.Default
                    .BlockFlags(["--force", "--allow-scripts"], "Overwriting files or running template scripts is not allowed", "Drop --force/--allow-scripts; generate into a new directory with -o")
                    .RequireFlagValuesWithinProject(OutputFlags), MinArgs = 1 },
            new("dotnet", "pack", "Create NuGet package", "safe dotnet pack [<project>]", SafetyLevel.SafeWrite, RunPack)
                { Policy = MsBuildPolicy() },
        ]);
    }

    private static readonly string[] OutputFlags = ["-o", "--output"];
    private static readonly string[] WatchCommands = ["run", "test", "build"];

    // MSBuild switches that run or load caller-chosen code (-p:PreBuildEvent=<shell>, -t:<target>,
    // -logger:<dll>) or write to caller-chosen paths (-pp:, -flp:logfile=, -bl:, -orc:). Building
    // the project still runs whatever its own files say; this only stops the CALLER from adding
    // code on the command line.
    private static readonly HashSet<string> MsBuildBlockedSwitches = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "property", "t", "target", "l", "logger", "dl", "distributedlogger", "rp", "restoreproperty",
        "pp", "preprocess", "orc", "outputresultscache", "irc", "inputresultscache", "inputresultscaches",
    };

    private static Policy MsBuildPolicy(bool isTest = false) => Policy.Default
        .BlockArgs(a => IsMsBuildOverride(a, isTest),
            "MSBuild property/target/logger overrides and response files are not allowed",
            "Set build options in the project file instead; use -c/-f/-r for configuration, framework and runtime")
        .RequireFlagValuesWithinProject(OutputFlags);

    /// <summary>True for a token MSBuild would read as one of <see cref="MsBuildBlockedSwitches"/>
    /// in any spelling (<c>-p:</c>, <c>--property:</c>, <c>/p:</c>, bare <c>-p</c>), a file logger
    /// or binary log with a path, or an <c>@file</c> response file. <paramref name="isTest"/> keeps
    /// <c>dotnet test --logger trx</c>, which names a VSTest logger rather than loading an MSBuild one,
    /// and bare <c>dotnet test -t</c> (<c>--list-tests</c>).</summary>
    internal static bool IsMsBuildOverride(string token, bool isTest = false)
    {
        if (token.StartsWith('@')) return true;
        string body;
        if (token.StartsWith("--")) body = token[2..];
        else if (token.StartsWith('-') || token.StartsWith('/')) body = token[1..];
        else return false;

        int sep = body.IndexOfAny([':', '=']);
        var name = sep >= 0 ? body[..sep] : body;
        if (isTest && (name.Equals("l", StringComparison.OrdinalIgnoreCase) || name.Equals("logger", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (isTest && sep < 0 && name.Equals("t", StringComparison.OrdinalIgnoreCase))
            return false;
        if (name.Equals("bl", StringComparison.OrdinalIgnoreCase) || name.Equals("binarylogger", StringComparison.OrdinalIgnoreCase))
            return sep >= 0;
        return MsBuildBlockedSwitches.Contains(name)
            || name.StartsWith("flp", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("fileloggerparameters", StringComparison.OrdinalIgnoreCase);
    }

    // Read-only
    internal static int RunListPackage(Ports p, string[] args)
        => Run.Tool(p, "dotnet", args.Length > 0 ? ["list", args[0], "package"] : (string[])["list", "package"]);

    internal static int RunListReference(Ports p, string[] args)
        => Run.Tool(p, "dotnet", args.Length > 0 ? ["list", args[0], "reference"] : (string[])["list", "reference"]);

    internal static int RunToolList(Ports p, string[] args) => Run.Tool(p, "dotnet", ["tool", "list", "-g"]);
    internal static int RunInfo(Ports p, string[] args)     => Run.Tool(p, "dotnet", ["--info"]);

    internal static int RunSlnList(Ports p, string[] args)
        => Run.Tool(p, "dotnet", args.Length > 0 ? ["sln", args[0], "list"] : (string[])["sln", "list"]);

    // Safe writes
    internal static int RunBuild(Ports p, string[] args)   => Run.Tool(p, "dotnet", ["build", ..args]);
    internal static int RunTest(Ports p, string[] args)    => Run.Tool(p, "dotnet", ["test", ..args]);
    internal static int RunRestore(Ports p, string[] args) => Run.Tool(p, "dotnet", ["restore", ..args]);
    internal static int RunRun(Ports p, string[] args)     => Run.Tool(p, "dotnet", ["run", ..args]);
    internal static int RunClean(Ports p, string[] args)   => Run.Tool(p, "dotnet", ["clean", ..args]);
    internal static int RunPublish(Ports p, string[] args) => Run.Tool(p, "dotnet", ["publish", ..args]);
    internal static int RunFormat(Ports p, string[] args)  => Run.Tool(p, "dotnet", ["format", ..args]);
    internal static int RunWatch(Ports p, string[] args)   => Run.Tool(p, "dotnet", ["watch", ..args]);

    internal static int RunToolInstall(Ports p, string[] args) => Run.Tool(p, "dotnet", ["tool", "install", "-g", ..args]);

    internal static int RunAddPackage(Ports p, string[] args) => Run.Tool(p, "dotnet", ["add", "package", ..args]);

    internal static int RunAddReference(Ports p, string[] args) => Run.Tool(p, "dotnet", ["add", "reference", ..args]);

    internal static int RunNew(Ports p, string[] args) => Run.Tool(p, "dotnet", ["new", ..args]);

    internal static int RunPack(Ports p, string[] args) => Run.Tool(p, "dotnet", ["pack", ..args]);
}
