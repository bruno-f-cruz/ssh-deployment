using Shush.Recipe.Options;

namespace Shush.Recipe.Steps;

/// <summary>
/// Deploys the clabe daemon with clabe's installer (scripts/install.ps1): installs uv and the clabe command if needed,
/// then <c>clabe daemon deploy</c> — installs the requested release next to the one running, switches the daemon to it
/// and starts it (or only starts it, or nothing, when it already runs that release with these hubs). Refused while a
/// session runs, unless <see cref="Force"/>. Runs as the SSH user, who must be the user logged on to the rig: the
/// daemon runs in their session.
/// </summary>
[Step("DeployClabeDaemon", Description = "Deploy clabe-daemon: install, update or roll back the clabe daemon to a clabe release (from PyPI) or a build of a commit of clabe's main branch, enrolled with the hubs, and start it. With stopOnly, only stop it (e.g. before rebuilding an experiment's environment).")]
public class DeployClabeDaemonStep : IRecipeStep
{
    [Input(OptionsFrom = "clabe.versions", Description = "The clabe the daemon runs: a release, e.g. 0.19.0, or a commit of clabe's main branch (its build), e.g. cf17fa8. \"lock\": the clabe lockRepository's uv.lock pins. \"latest\" (or empty): the newest release.")]
    public string Version { get; init; } = "latest";

    [Input(Description = "The experiment repository whose uv.lock \"lock\" follows, e.g. ${clone.clonedPath}.")]
    public string? LockRepository { get; init; }

    [Input(Description = "The hubs the daemon enrolls with, ';'-separated; \"none\": no hub. Empty: leave them as they are.")]
    public string? Hubs { get; init; }

    [Input(Description = "Stop or restart the daemon even while it runs a session (the session is interrupted).")]
    public bool Force { get; init; }

    [Input(Description = "Only install the clabe command and stop the daemon; a later DeployClabeDaemon starts it again.")]
    public bool StopOnly { get; init; }

    [Input(OptionsFrom = "clabe.installers", Description = "The version of clabe's installer: a clabe release tag (e.g. v0.19.0), a commit, or main. Builds (a commit as version or cliVersion, or a lock on one) need an installer from cf17fa8 on.")]
    public string Installer { get; init; } = "main";

    [Input(OptionsFrom = "clabe.versions", Description = "The clabe the `clabe` command is installed at: a release, e.g. 0.19.0, or a commit (its build). Empty, \"lock\" or \"latest\": the installer's default (the build -Lock or -Commit names, else the newest release).")]
    public string? CliVersion { get; init; }

    [Input(Description = "The OpenTelemetry collector the daemon sends its logs to, e.g. http://localhost:4317: saved as the user's DAEMON_CLABE_OTEL_ENDPOINT (unless the daemon runs a session and force is off). Empty: left as it is.")]
    public string? OtelEndpoint { get; init; }

    /// <summary>The extras the `clabe` command is installed with (the installer's own default).</summary>
    public const string CliExtras = "frontend,otel";

    /// <summary>The extras the daemon is installed with (the installer's own default).</summary>
    public const string DaemonExtras = "frontend,otel";

    /// <summary>The daemon's port when DAEMON_CLABE_PORT is not set (clabe's default).</summary>
    public const int DaemonPort = 24070;

    public async Task ExecuteAsync(MachineContext context, CancellationToken cancellationToken = default)
    {
        var build = await CheckVersionAsync(ClabeReleases.Shared, cancellationToken);
        if (build is null && Commit() is { } commit)
            build = await ClabeReleases.Shared.FindBuildAsync(commit, cancellationToken);
        await context.RunCommandsAsync(BuildCommands(build?.Url), cancellationToken);
    }

    /// <summary>The commit this step deploys (as version, or as cliVersion), if it deploys a build.</summary>
    private string? Commit() =>
        new[] { Version, CliVersion }.Select(v => (v ?? "").Trim()).FirstOrDefault(ClabeReleases.IsCommit)?.ToLowerInvariant();

    /// <summary>
    /// The PowerShell run on the rig: clabe's installer at <see cref="Installer"/>, with this step's options. A build
    /// (a commit) is installed from <paramref name="buildUrl"/>, its wheel, when known: the rig then never asks GitHub's
    /// API which wheel the commit is (60 requests an hour per address); else the installer looks it up (-Commit).
    /// </summary>
    public string[] BuildCommands(string? buildUrl = null)
    {
        var wheel = string.IsNullOrWhiteSpace(buildUrl) ? null : buildUrl.Trim();
        var arguments = new List<string>();
        if (StopOnly)
        {
            arguments.Add("-StopDaemon");
        }
        else
        {
            var version = (Version ?? "").Trim();
            if (version.Equals("lock", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(LockRepository))
                    throw new InvalidOperationException("version \"lock\" needs lockRepository: the repository whose uv.lock pins clabe.");
                arguments.Add($"-Lock {Quote(LockRepository)}");
            }
            else if (ClabeReleases.IsCommit(version))
            {
                arguments.Add(wheel is null
                    ? $"-Commit {Quote(version.ToLowerInvariant())}"
                    : $"-Package {Quote($"aind-clabe[{DaemonExtras}] @ {wheel}")}");
            }
            else if (version.Length > 0 && !version.Equals("latest", StringComparison.OrdinalIgnoreCase))
            {
                arguments.Add($"-Version {Quote(version)}");
            }
            if (!string.IsNullOrWhiteSpace(Hubs))
                arguments.Add($"-Hubs {Quote(Hubs.Trim())}");
        }
        var cli = (CliVersion ?? "").Trim();
        if (ClabeReleases.IsCommit(cli))
        {
            // A build has no PyPI version to pin: the command is installed from its wheel, or (unknown) from -Commit.
            var version = (Version ?? "").Trim();
            if (!StopOnly && !version.Equals(cli, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"cliVersion {cli} is a build: version must be the same commit (one build for both).");
            if (wheel is not null)
                arguments.Add($"-CliPackage {Quote($"aind-clabe[{CliExtras}] @ {wheel}")}");
            else if (StopOnly)
                arguments.Add($"-Commit {Quote(cli.ToLowerInvariant())}");
        }
        else
        {
            cli = cli.TrimStart('v', 'V');
            if (cli.Length > 0 && !cli.Equals("lock", StringComparison.OrdinalIgnoreCase) && !cli.Equals("latest", StringComparison.OrdinalIgnoreCase))
                arguments.Add($"-CliPackage {Quote($"aind-clabe[{CliExtras}]=={cli}")}");
        }
        arguments.Add(Force ? "-Force" : "-Force:$false");

        var installer = string.IsNullOrWhiteSpace(Installer) ? "main" : Installer.Trim();
        return
        [
            "$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'",
            .. OtelCommands(),
            $"$install = [scriptblock]::Create((Invoke-RestMethod -UseBasicParsing {Quote(ClabeReleases.InstallerUrl(installer))}))",
            $"& $install {string.Join(' ', arguments)}",
        ];
    }

    /// <summary>
    /// Saves <see cref="OtelEndpoint"/> as the user's DAEMON_CLABE_OTEL_ENDPOINT, read by the daemon when it starts. Not
    /// while the daemon runs a session (busy or leased) unless <see cref="Force"/>: the installer refuses then, and a
    /// refused deploy changes nothing. Nothing when stopping only, or no endpoint is given.
    /// </summary>
    private string[] OtelCommands()
    {
        if (StopOnly || string.IsNullOrWhiteSpace(OtelEndpoint))
            return [];
        var save = $"[Environment]::SetEnvironmentVariable('DAEMON_CLABE_OTEL_ENDPOINT', {Quote(OtelEndpoint.Trim())}, 'User')";
        if (Force)
            return [save];
        return
        [
            $"$port = if ($env:DAEMON_CLABE_PORT) {{ $env:DAEMON_CLABE_PORT }} else {{ {DaemonPort} }}",
            "$daemon = try { Invoke-RestMethod -UseBasicParsing -TimeoutSec 3 ('http://127.0.0.1:' + $port + '/api/daemon/info') } catch { $null }",
            $"if (-not ($daemon -and $daemon.status -in @('busy', 'leased'))) {{ {save} }}",
        ];
    }

    /// <summary>
    /// Refuses a release with no builds before touching the rig — only on a list just read from GitHub, so a version
    /// typed by hand is never refused on stale or missing data: a release published minutes ago, or GitHub unreachable
    /// or rate-limited, lets the deploy go on, and the rig's install then says whether the release exists.
    /// </summary>
    /// <returns>The build, when the version is a commit that has one.</returns>
    public async Task<ClabeRelease?> CheckVersionAsync(ClabeReleases releases, CancellationToken cancellationToken = default)
    {
        var version = (Version ?? "").Trim().TrimStart('v', 'V');
        if (StopOnly || version.Length == 0
            || version.Equals("lock", StringComparison.OrdinalIgnoreCase)
            || version.Equals("latest", StringComparison.OrdinalIgnoreCase))
            return null;
        if (ClabeReleases.IsCommit(version))
            return await CheckBuildAsync(releases, version, cancellationToken);
        if ((await releases.GetAsync(cancellationToken)).Any(r => r.Version.Equals(version, StringComparison.OrdinalIgnoreCase)))
            return null; // known: no need to ask GitHub again
        var known = await releases.GetFreshAsync(cancellationToken);
        if (known is null || known.Count == 0 || known.Any(r => r.Version.Equals(version, StringComparison.OrdinalIgnoreCase)))
            return null;
        var recent = string.Join(", ", known.Take(5).Select(r => r.Version));
        throw new InvalidOperationException(
            $"clabe {version} is not a release with builds (https://github.com/{ClabeReleases.Repository}/releases). Recent ones: {recent}.");
    }

    /// <summary>
    /// The build of a commit; refuses a commit with no build, on a list just read from GitHub only (as for releases).
    /// <c>null</c> when GitHub cannot be read: the installer then looks the build up.
    /// </summary>
    private static async Task<ClabeRelease?> CheckBuildAsync(ClabeReleases releases, string commit, CancellationToken cancellationToken)
    {
        if (ClabeReleases.FindBuild(await releases.GetAsync(cancellationToken), commit) is { } cached)
            return cached;
        var known = await releases.GetFreshAsync(cancellationToken);
        if (known is null || known.Count == 0)
            return null;
        if (ClabeReleases.FindBuild(known, commit) is { } fresh)
            return fresh;
        throw new InvalidOperationException(
            $"clabe has no build of commit {commit} (one per commit pushed to main, the newest 100): https://github.com/{ClabeReleases.Repository}/releases/tag/{ClabeReleases.BuildsTag}.");
    }

    private static string Quote(string value) => $"'{value.Replace("'", "''")}'";
}
