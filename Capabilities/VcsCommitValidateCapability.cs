using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Validates a commit message deterministically against structural Git conventions and
/// Conventional Commits. Returns machine-readable errors, warnings and parsed header fields.
/// </summary>
public sealed class VcsCommitValidateCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.commit.validate";

    /// <summary>Describes the commit message validation capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Validate Commit Message",
        Description =
            "Validates a commit message before committing: non-empty subject, length limits, blank line before the body, " +
            "line wrapping, trailing whitespace and Conventional Commits structure when requested or detected.",
        Tags = ["vcs", "git", "commit", "message", "validate", "conventions", "read"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["message"],
        Outputs = ["validation"],
        Permissions = [],
        Skills = ["vcs-commit-messages", "vcs-atomic-commits", "vcs-procedure-create-commit"],
        Requires = [VcsRepositoryInspectCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["message"],
              "properties": {
                "message": {
                  "type": "string",
                  "description": "Complete commit message including subject and optional body."
                },
                "convention": {
                  "type": "string",
                  "enum": ["auto", "conventional", "plain"],
                  "description": "Validation convention. auto validates Conventional Commits structure only when the subject matches it; conventional requires it; plain checks structural rules only. Defaults to auto."
                }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Validates the supplied commit message.</summary>
    public Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string message;
        string convention;
        try
        {
            message = CapabilityArguments.GetRequiredString(invocation.Arguments, "message");
            convention = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "convention", "auto", "auto", "conventional", "plain");
        }
        catch (ArgumentException ex)
        {
            return Task.FromResult(CapabilityResult.Fail(ex.Message, "invalid_arguments"));
        }

        var result = CommitMessageValidator.Validate(message, convention);
        return Task.FromResult(JsonOutput.Ok(result.ToJson()));
    }
}
