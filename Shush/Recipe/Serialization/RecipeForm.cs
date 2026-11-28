using System.Text.RegularExpressions;

namespace Shush.Recipe.Serialization;

public enum PropertyEditorKind
{
    Text,
    Dropdown,
    Collection,
    Boolean,
}

/// <summary>A single editable recipe parameter, projected from a <see cref="ParamDecl"/> for the UI.</summary>
public sealed class RecipeField
{
    public required string Name { get; init; }
    public required string Label { get; init; }
    public required PropertyEditorKind Kind { get; init; }
    public string? Default { get; init; }

    /// <summary>Shown under the field.</summary>
    public string? Help { get; init; }

    public IReadOnlyList<string> Options { get; init; } = [];

    /// <summary>A text field's suggestions, from this option source (e.g. <c>clabe.versions</c>).</summary>
    public string? OptionsFrom { get; init; }

    /// <summary>Set once per deployment, then read-only on the deploy screen.</summary>
    public bool Fixed { get; init; }

    /// <summary>A param with no declared default is required — the operator must supply a value. A boolean never is
    /// (unset is false).</summary>
    public bool Required => Default is null && Kind != PropertyEditorKind.Boolean;
}

/// <summary>
/// Projects a <see cref="RecipeDocument"/>'s declared params into UI form fields. Replaces the
/// old reflection-over-recipe-properties binder — params are now data, not CLR properties.
/// </summary>
public static partial class RecipeFormBinder
{
    public static List<RecipeField> GetFields(RecipeDocument document) =>
        document.Params
            .Select(kv => new RecipeField
            {
                Name = kv.Key,
                Label = string.IsNullOrWhiteSpace(kv.Value.Label) ? Humanize(kv.Key) : kv.Value.Label!,
                Kind = kv.Value.Type switch
                {
                    ParamType.Dropdown => PropertyEditorKind.Dropdown,
                    ParamType.Collection => PropertyEditorKind.Collection,
                    ParamType.Boolean => PropertyEditorKind.Boolean,
                    _ => PropertyEditorKind.Text,
                },
                Default = kv.Value.Default,
                Help = string.IsNullOrWhiteSpace(kv.Value.Help) ? null : kv.Value.Help.Trim(),
                Options = kv.Value.Options ?? [],
                OptionsFrom = kv.Value.OptionsFrom,
                Fixed = kv.Value.IsFixed,
            })
            .ToList();

    private static string Humanize(string name)
    {
        var spaced = SpacingPattern().Replace(name, " $1");
        return char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }

    [GeneratedRegex("(?<!^)([A-Z])")]
    private static partial Regex SpacingPattern();
}
