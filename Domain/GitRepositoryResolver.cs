using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Domain;

/// <summary>Resolved Git repository locations for the current AIO project.</summary>
internal sealed record GitRepository(string ProjectRoot, string Root, string GitDir);

/// <summary>Locates the Git repository containing the AIO project root.</summary>
internal static class GitRepositoryResolver
{
    public static async Task<(GitRepository? Repository, CapabilityResult? Failure)> ResolveAsync(
        IPluginContext services,
        GitRunner git,
        CancellationToken cancellationToken)
    {
        string projectRoot;
        try
        {
            projectRoot = Path.GetFullPath(services.Project.RootPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (null, CapabilityResult.Fail($"The project root path is invalid: {ex.Message}", "invalid_project_root"));
        }

        var outcome = await git.RunAsync(
            projectRoot,
            ["rev-parse", "--show-toplevel", "--absolute-git-dir", "--is-bare-repository", "--is-inside-work-tree"],
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!outcome.Started)
        {
            return (null, GitErrors.GitUnavailable(outcome));
        }

        var lines = GitRunner.Lines(outcome.StandardOutput);
        if (!outcome.Succeeded || lines.Count < 4)
        {
            var error = GitRunner.DescribeFailure(outcome);
            return (null, CapabilityResult.Fail(
                $"The project directory '{projectRoot}' is not inside a Git working tree: {error}",
                "not_a_git_repository"));
        }

        var root = lines[0];
        var gitDir = lines[1];
        var isBare = lines[2].Equals("true", StringComparison.OrdinalIgnoreCase);
        var insideWorkTree = lines[3].Equals("true", StringComparison.OrdinalIgnoreCase);

        if (isBare || !insideWorkTree)
        {
            return (null, CapabilityResult.Fail(
                "The project is a bare Git repository. Working-tree capabilities require a non-bare repository with a checkout.",
                "unsupported_repository"));
        }

        try
        {
            root = Path.GetFullPath(root);
            gitDir = Path.GetFullPath(gitDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (null, CapabilityResult.Fail($"Git returned an invalid repository path: {ex.Message}", "invalid_repository_path"));
        }

        return (new GitRepository(projectRoot, root, gitDir), null);
    }
}

/// <summary>Validates and converts paths so they stay inside the repository root.</summary>
internal static class RepoPath
{
    public static bool IsWithinRoot(string root, string fullPath)
    {
        var normalizedRoot = Path.GetFullPath(root);
        var rootWithSeparator = Path.EndsInDirectorySeparator(normalizedRoot)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        var normalizedPath = Path.GetFullPath(fullPath);
        return normalizedPath.Equals(normalizedRoot, StringComparison.Ordinal) ||
               normalizedPath.StartsWith(rootWithSeparator, StringComparison.Ordinal);
    }

    /// <summary>
    /// Validates a user-supplied repository path or pathspec and returns its repository-relative POSIX form.
    /// Absolute paths are accepted only when they resolve inside the repository root.
    /// </summary>
    public static string ResolveRepositoryPath(string repoRoot, string path, string argumentName = "path")
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException($"Argument '{argumentName}' must contain non-empty paths.");
        }

        if (path.Contains('\0'))
        {
            throw new ArgumentException($"Argument '{argumentName}' contains an invalid null character.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(repoRoot, path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"Argument '{argumentName}' contains an invalid path '{path}': {ex.Message}");
        }

        if (!IsWithinRoot(repoRoot, fullPath))
        {
            throw new ArgumentException($"Path '{path}' resolves outside the repository root.");
        }

        var relative = Path.GetRelativePath(Path.GetFullPath(repoRoot), fullPath).Replace('\\', '/');
        if (relative == ".")
        {
            throw new ArgumentException($"Argument '{argumentName}' must reference a path inside the repository, not the repository root.");
        }

        return relative;
    }

    public static IReadOnlyList<string> ResolveRepositoryPaths(string repoRoot, IReadOnlyList<string> paths, string argumentName)
    {
        var resolved = new List<string>(paths.Count);
        foreach (var path in paths)
        {
            resolved.Add(ResolveRepositoryPath(repoRoot, path, argumentName));
        }

        return resolved.Distinct(StringComparer.Ordinal).ToList();
    }

    public static string Combine(string repoRoot, string repositoryRelativePath) =>
        Path.GetFullPath(Path.Combine(repoRoot, repositoryRelativePath.Replace('/', Path.DirectorySeparatorChar)));
}

/// <summary>Validates Git ref names, revisions, remote names and URLs before passing them to Git.</summary>
internal static class GitRefValidator
{
    public static string? ValidateBranchOrTagName(string? name, string argumentName = "name")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return $"Argument '{argumentName}' is required and must be a non-empty ref name.";
        }

        if (name.Length > 200)
        {
            return $"Argument '{argumentName}' is too long for a Git ref name (maximum 200 characters).";
        }

        if (name.StartsWith('-'))
        {
            return $"Argument '{argumentName}' must not start with '-'.";
        }

        if (name.StartsWith('/') || name.EndsWith('/') || name.Contains("//", StringComparison.Ordinal))
        {
            return $"Argument '{argumentName}' contains invalid '/' placement.";
        }

        if (name.EndsWith('.') || name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
        {
            return $"Argument '{argumentName}' must not end with '.' or '.lock'.";
        }

        if (name is "@" || name.Equals("HEAD", StringComparison.Ordinal))
        {
            return $"Argument '{argumentName}' cannot be '{name}'.";
        }

        if (name.Contains("..", StringComparison.Ordinal) || name.Contains("@{", StringComparison.Ordinal))
        {
            return $"Argument '{argumentName}' contains an invalid sequence ('..' or '@{{').";
        }

        foreach (var character in name)
        {
            if (character < 0x20 || character == 0x7f || char.IsWhiteSpace(character) ||
                character is '~' or '^' or ':' or '?' or '*' or '[' or '\\')
            {
                return $"Argument '{argumentName}' contains a character that Git does not allow in ref names.";
            }
        }

        foreach (var component in name.Split('/'))
        {
            if (component.Length == 0 || component.StartsWith('.') || component.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            {
                return $"Argument '{argumentName}' contains an invalid path component.";
            }
        }

        return null;
    }

    public static string? ValidateRevision(string? revision, string argumentName = "ref")
    {
        if (string.IsNullOrWhiteSpace(revision))
        {
            return $"Argument '{argumentName}' is required and must be a non-empty revision.";
        }

        var value = revision.Trim();
        if (value.Length > 250)
        {
            return $"Argument '{argumentName}' is too long for a Git revision.";
        }

        if (value.StartsWith('-'))
        {
            return $"Argument '{argumentName}' must not start with '-'.";
        }

        foreach (var character in value)
        {
            if (character < 0x20 || character == 0x7f || char.IsWhiteSpace(character))
            {
                return $"Argument '{argumentName}' contains characters that are not valid in a Git revision.";
            }
        }

        return null;
    }

    public static string? ValidateRemoteName(string? name, string argumentName = "name")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return $"Argument '{argumentName}' is required and must be a non-empty remote name.";
        }

        if (name.Length > 100)
        {
            return $"Argument '{argumentName}' is too long for a remote name.";
        }

        if (name.StartsWith('-'))
        {
            return $"Argument '{argumentName}' must not start with '-'.";
        }

        foreach (var character in name)
        {
            if (character < 0x20 || character == 0x7f || char.IsWhiteSpace(character) || character is '~' or '^' or ':' or '?' or '*' or '[' or '\\')
            {
                return $"Argument '{argumentName}' contains characters that are not valid in a remote name.";
            }
        }

        if (name.Contains("..", StringComparison.Ordinal) || name.Contains("@{", StringComparison.Ordinal))
        {
            return $"Argument '{argumentName}' contains an invalid sequence.";
        }

        return null;
    }

    public static string? ValidateRemoteUrl(string? url, string argumentName = "url")
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return $"Argument '{argumentName}' is required and must be a non-empty URL.";
        }

        if (url.Length > 2048)
        {
            return $"Argument '{argumentName}' is too long.";
        }

        if (url.StartsWith('-'))
        {
            return $"Argument '{argumentName}' must not start with '-'.";
        }

        foreach (var character in url)
        {
            if (character < 0x20 || character == 0x7f)
            {
                return $"Argument '{argumentName}' contains control characters.";
            }
        }

        return null;
    }
}
