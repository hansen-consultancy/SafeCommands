using SafeCommands.Infrastructure;
using SafeCommands.Infrastructure.Ports;
using SafeCommands.Registry;
using SafeCommands.Safety;
using SafeCommands.Sugar;

namespace SafeCommands.Commands;

/// <summary>
/// Proxy commands for tools not in the main groups.
/// Each entry defines exactly which subcommands/flags are allowed; those entries are compiled
/// into a per-tool <see cref="Policy"/> (an <c>AllowSubcommands</c> chain) enforced centrally at
/// dispatch, so the handlers themselves do no subcommand/flag matching.
/// </summary>
static class ProxyCommands
{
    // curl write-method flags: blocked up front so the message stays curl-specific rather than
    // surfacing as a generic "flag not allowed under subcommand".
    private static readonly string[] CurlWriteFlags =
        ["-X", "--request", "-d", "--data", "--data-raw", "--data-binary", "-F", "--form", "--upload-file", "-T"];

    // Allowed proxy patterns: tool -> allowed subcommand prefixes
    private static readonly Dictionary<string, AllowedProxy[]> AllowedProxies = new(StringComparer.OrdinalIgnoreCase)
    {
        // GitHub CLI (gh)
        ["gh"] =
        [
            new("pr list", ["--state", "--base", "--head", "--label", "--author", "--limit", "--json", "--search"]),
            new("pr view", ["--json", "--web"]),
            new("pr status", []),
            new("pr checks", []),
            new("pr diff", []),
            // Write verbs. Creation is additive and reversible (close the PR/issue), and `gh api`
            // already reaches it via POST-via-fields, so the ergonomic front door adds no new
            // capability. The risk here is flag-shaped, not command-shaped:
            //   --repo/-R      omitted: pins the write to the current repo, so a PR/issue body
            //                  can't be aimed at an attacker-controlled repo.
            //   --body-file/-F omitted: no arbitrary file read into a possibly-public body
            //                  (the exfil class of I4, different transport). --template/-T and
            //                  --editor/-e are out for the same reason / interactivity.
            // Note -F means --body-file here but --field under `api`; flags are per-subcommand,
            // so the two never mix. `gh pr create` pushes the current branch if unpushed — a push
            // the git policy never sees, accepted because `safe git push` is already allowed.
            // BLOCKED: pr merge, pr close, issue close — those act on others' work.
            //
            // Allowlist flags match case-sensitively (STRIDE E6), so "-t"/"-r" admit only
            // --title/--reviewer, never their uppercase twins "-T" (--template) / "-R" (--repo).
            new("pr create", ["--title", "-t", "--body", "-b", "--base", "-B", "--head", "-H",
                "--draft", "-d", "--fill", "-f", "--assignee", "-a", "--label", "-l", "--reviewer", "-r"]),
            new("issue create", ["--title", "-t", "--body", "-b", "--assignee", "-a", "--label", "-l"]),
            new("issue list", ["--state", "--label", "--author", "--limit", "--json", "--search", "--assignee"]),
            new("issue view", ["--json", "--web"]),
            new("issue status", []),
            new("repo view", ["--json", "--web"]),
            new("repo list", ["--json", "--limit", "--language"]),
            new("run list", ["--limit", "--json", "--workflow", "--branch"]),
            new("run view", ["--json", "--log"]),
            // -f/-F send fields, -q/--jq filter output, --paginate/--cache for reads.
            // -X/--method AND -H/--header deliberately omitted: gh api auto-selects POST when fields
            // are present and GET otherwise, so reads and resource creation work while DELETE/PUT/PATCH
            // stay blocked. -H is excluded so the method confinement can't be bypassed via a
            // method-override header (e.g. X-HTTP-Method-Override) — the boundary stays structural
            // rather than depending on the remote server declining such headers.
            new("api", ["-f", "--raw-field", "-F", "--field", "-q", "--jq", "--paginate", "--cache"]),
            new("auth status", []),
        ],

        // Azure CLI
        ["az"] =
        [
            new("account show", []),
            new("account list", []),
            new("group list", ["--output"]),
            new("resource list", ["--resource-group", "--output"]),
            new("webapp list", ["--resource-group", "--output"]),
            new("functionapp list", ["--resource-group", "--output"]),
            new("storage account list", ["--resource-group", "--output"]),
            new("aks list", ["--resource-group", "--output"]),
            new("acr list", ["--resource-group", "--output"]),
            new("keyvault list", ["--resource-group", "--output"]),
            new("monitor log-analytics workspace list", ["--resource-group", "--output"]),
        ],

        // kubectl
        ["kubectl"] =
        [
            new("get", ["--namespace", "-n", "--output", "-o", "--all-namespaces", "-A", "--selector", "-l", "--watch", "-w"]),
            new("describe", ["--namespace", "-n"]),
            new("logs", ["--namespace", "-n", "--tail", "--since", "-c", "--container", "--previous"]),
            new("top", ["--namespace", "-n"]),
            new("config current-context", []),
            new("config get-contexts", []),
            new("version", []),
            new("cluster-info", []),
            new("api-resources", []),
        ],

        // curl (GET only)
        ["curl"] =
        [
            // -o/--output and -w/--write-out omitted: both write caller-chosen files (-w via %output{}).
            new("", ["-s", "--silent", "-S", "--show-error", "-L", "--location", "-H", "--header",
                "--max-time", "--connect-timeout",
                "-I", "--head", "-v", "--verbose", "-k", "--insecure"]),
        ],

        // terraform - EXPLICITLY NO destroy/apply (wiped 2.5 years of production data in real incidents)
        ["terraform"] =
        [
            new("plan", ["-var", "-var-file", "-target", "-out", "-no-color"]),
            new("validate", ["-no-color"]),
            new("fmt", ["-check", "-diff", "-recursive"]),
            new("init", ["-backend=false", "-upgrade", "-no-color"]),
            new("show", ["-json", "-no-color"]),
            new("state list", []),
            new("state show", []),
            new("output", ["-json", "-no-color"]),
            new("version", []),
            new("providers", []),
            new("workspace list", []),
            new("workspace show", []),
            // BLOCKED: destroy, apply, import, taint, untaint -- too dangerous
        ],

        // python/pip (install runs setup.py - supply chain risk)
        ["pip"] =
        [
            new("install", ["-r", "--requirement", "--upgrade", "-U", "--no-build-isolation"]),
            new("list", ["--outdated", "--format"]),
            new("show", []),
            new("freeze", []),
            new("check", []),
        ],

        // cargo (Rust)
        ["cargo"] =
        [
            new("build", ["--release", "--target", "--features", "--all-features"]),
            new("test", ["--release", "--", "--test-threads"]),
            new("check", []),
            new("clippy", ["--", "-W", "-D", "-A"]),
            new("fmt", ["--check"]),
            new("run", ["--release", "--"]),
            new("doc", ["--open", "--no-deps"]),
            new("tree", ["--depth", "-d"]),
            new("update", []),
            new("clean", []),
        ],

        // make
        ["make"] =
        [
            // VAR=value overrides are blocked in PolicyFor (SHELL= turns any recipe into a shell),
            // and -C/--directory must stay inside the project.
            new("", ["-j", "--jobs", "-C", "--directory"]),
        ],
    };

    public static void Register(List<CommandDefinition> commands)
    {
        commands.Add(new("proxy", "run", "Run a command through the safety proxy",
            "safe proxy <tool> <args...>", SafetyLevel.CheckedWrite, RunProxy));

        // One command per allowlisted tool, each carrying the policy compiled from its entries.
        // The tool varies per command, so the handler closes over the tool name.
        commands.Add(new("proxy", "curl", "HTTP GET request via curl",
            "safe proxy curl <url> [-s] [-H <header>]", SafetyLevel.ReadOnly, (p, a) => RunTool(p, "curl", [.. CurlPinnedArgs, .. a]))
            { Policy = PolicyFor("curl") });
        commands.Add(new("proxy", "gh", "GitHub CLI (read ops + PR/issue create)",
            "safe proxy gh <command>", SafetyLevel.SafeWrite, (p, a) => RunTool(p, "gh", a))
            { Policy = PolicyFor("gh") });
        commands.Add(new("proxy", "az", "Azure CLI (read-only ops)",
            "safe proxy az <command>", SafetyLevel.ReadOnly, (p, a) => RunTool(p, "az", a))
            { Policy = PolicyFor("az") });
        commands.Add(new("proxy", "kubectl", "Kubernetes CLI (read-only ops)",
            "safe proxy kubectl <command>", SafetyLevel.ReadOnly, (p, a) => RunTool(p, "kubectl", a))
            { Policy = PolicyFor("kubectl") });
        commands.Add(new("proxy", "terraform", "Terraform (read/plan ops)",
            "safe proxy terraform <command>", SafetyLevel.ReadOnly, (p, a) => RunTool(p, "terraform", a))
            { Policy = PolicyFor("terraform") });
        commands.Add(new("proxy", "pip", "Python pip (install/list)",
            "safe proxy pip <command>", SafetyLevel.SafeWrite, (p, a) => RunTool(p, "pip", a))
            { Policy = PolicyFor("pip") });
        commands.Add(new("proxy", "cargo", "Rust cargo (build/test)",
            "safe proxy cargo <command>", SafetyLevel.SafeWrite, (p, a) => RunTool(p, "cargo", a))
            { Policy = PolicyFor("cargo") });
        commands.Add(new("proxy", "make", "Run make targets",
            "safe proxy make [target]", SafetyLevel.SafeWrite, (p, a) => RunTool(p, "make", a))
            { Policy = PolicyFor("make") });
    }

    /// <summary>
    /// Compiles a tool's <see cref="AllowedProxies"/> entries into its declared policy: an
    /// <c>AllowSubcommands</c> chain (prefix + per-subcommand flag allowlist). curl additionally
    /// blocks write-method flags first so the rejection message stays curl-specific.
    /// </summary>
    private static Policy PolicyFor(string tool)
    {
        var subs = AllowedProxies[tool]
            .Select(p => new Subcommand(p.SubcommandPrefix, p.AllowedFlags))
            .ToList();

        var policy = tool.ToLowerInvariant() switch
        {
            "curl" => Policy.Default
                .BlockFlags(CurlWriteFlags,
                    "Only GET/HEAD requests are allowed through proxy",
                    "Remove -X/-d/-F flags for read-only curl")
                .BlockArgs(a => a.StartsWith('@'),
                    "curl @file arguments read local files", "Pass header values inline"),
            "make" => Policy.Default
                .BlockArgs(a => !a.StartsWith('-') && a.Contains('='),
                    "make variable overrides (VAR=value) are not allowed", "Set variables in the Makefile")
                .RequireFlagValuesWithinProject(["-C", "--directory"]),
            "gh" => Policy.Default
                .BlockArgs(IsGraphQlEndpoint,
                    "gh api graphql is not allowed: mutations there bypass the POST-only confinement",
                    "Use a REST endpoint")
                .BlockArgs(a => a.Contains("=@"),
                    "gh api fields read from files (key=@path) are not allowed", "Pass the value inline with -f"),
            _ => Policy.Default,
        };
        return policy.AllowSubcommands(subs);
    }

    // "graphql", "/graphql" or a full URL ending in /graphql — every spelling gh api accepts for it.
    private static bool IsGraphQlEndpoint(string token)
    {
        var path = token.Split('?')[0].TrimEnd('/');
        return path.Equals("graphql", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/graphql", StringComparison.OrdinalIgnoreCase);
    }

    // -q: ignore ~/.curlrc (must be first). --proto/--proto-redir: http(s) only, so no file:// reads.
    private static readonly string[] CurlPinnedArgs = ["-q", "--proto", "=http,https", "--proto-redir", "=http,https"];

    /// <summary>
    /// Thin re-dispatcher for the explicit <c>safe proxy run &lt;tool&gt; &lt;args...&gt;</c> form:
    /// resolves the per-tool command and routes it back through <see cref="CommandDispatcher"/> so
    /// that tool's policy is the single source of enforcement.
    /// </summary>
    private static int RunProxy(Ports p, string[] args)
    {
        if (args.Length == 0)
        {
            p.Render.Error("Usage: safe proxy <tool> <args...>");
            p.Render.Info($"Supported tools: {string.Join(", ", AllowedProxies.Keys.OrderBy(k => k))}");
            return 1;
        }

        var tool = args[0];
        var rest = args[1..];
        var found = CommandRegistry.Find("proxy", tool);
        if (found is null)
        {
            p.Render.Blocked($"proxy {tool}",
                $"Tool '{tool}' is not in the proxy allowlist",
                $"Supported: {string.Join(", ", AllowedProxies.Keys.OrderBy(k => k))}");
            return 1;
        }
        return CommandDispatcher.Execute(found, p, "proxy", tool, rest);
    }

    /// <summary>
    /// Executes an allowlisted tool. Subcommand/flag validation has already run as the command's
    /// policy; the only check left here is the usage/environment one: that the tool is installed.
    /// </summary>
    private static int RunTool(Ports p, string tool, string[] args)
    {
        if (!ProcessRunner.CommandExists(tool))
        {
            p.Render.Error($"Tool '{tool}' is not installed or not in PATH");
            return 1;
        }
        return Run.Tool(p, tool, args);
    }

    private record AllowedProxy(string SubcommandPrefix, string[] AllowedFlags);
}
