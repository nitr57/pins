// SPDX-License-Identifier: MPL-2.0

using NINA.Sequencer;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Serialization;
using NINA.Sequencer.Trigger;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NINA.Mcp.Adapter.Sequence;

/// <summary>
/// A short id of what a sequence would do: its saved form, the state of every entity (finished and disabled ones are skipped)
/// and the content of its linked templates. Computed from the sequence itself, so it also changes with an edit made in
/// Touch-N-Stars. Which parts are folded open in the editor does not count.
/// </summary>
internal static partial class SequenceRevision {

    private const int MaxDepth = 64;

    /// <summary>Runs on the dispatcher. Refreshes the names of linked templates, as loading and validating do.</summary>
    public static string Of(ISequenceContainer root, ISequencerFactory factory) {
        var text = new StringBuilder();
        var converter = new SequenceJsonConverter(factory);

        // Before the first container is written: the start refreshes them too, and the names are part of the saved form.
        RefreshLinks(root, 0);
        Append(root, converter, text, 0);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    [GeneratedRegex("^\\s*\"\\w*Expanded\":.*$", RegexOptions.Multiline)]
    private static partial Regex FoldState();

    private static void RefreshLinks(ISequenceContainer container, int depth) {
        foreach (var child in container.GetItemsSnapshot().OfType<ISequenceContainer>()) {
            if (child is LinkedTemplateContainer linked) {
                if (!linked.HasOpenEdits) {
                    linked.RefreshLinkState();
                }
            } else if (depth < MaxDepth) {
                RefreshLinks(child, depth + 1);
            }
        }
    }

    private static void Append(ISequenceContainer container, SequenceJsonConverter converter, StringBuilder text, int depth) {
        text.Append(FoldState().Replace(converter.Serialize(container), string.Empty)).Append('\n');
        AppendStates(container, converter, text, depth);
    }

    private static void AppendStates(ISequenceContainer container, SequenceJsonConverter converter, StringBuilder text, int depth) {
        if (depth > MaxDepth) {
            throw new InvalidOperationException("The sequence is nested too deeply.");
        }

        if (container is IConditionable conditionable) {
            foreach (ISequenceCondition condition in conditionable.GetConditionsSnapshot()) {
                text.Append(condition.Status).Append(',');
            }
        }

        if (container is ITriggerable triggerable) {
            foreach (ISequenceTrigger trigger in triggerable.GetTriggersSnapshot()) {
                text.Append(trigger.Status).Append(',');
            }
        }

        foreach (ISequenceItem item in container.GetItemsSnapshot()) {
            text.Append(item.Status).Append(',');

            if (item is LinkedTemplateContainer linked) {
                AppendLinked(linked, converter, text, depth + 1);
            } else if (item is ISequenceContainer child) {
                text.Append('(');
                AppendStates(child, converter, text, depth + 1);
                text.Append(')');
            }
        }
    }

    // The saved form of a link only names its template. A start loads the content anew from the template library, unless the
    // user is editing it, so the content counts as it would be loaded now. On a copy: the sequence stays as it is.
    private static void AppendLinked(LinkedTemplateContainer linked, SequenceJsonConverter converter, StringBuilder text, int depth) {
        var content = linked;

        if (!linked.HasOpenEdits) {
            content = (LinkedTemplateContainer)linked.Clone();
            content.TryResolveTemplate();
        }

        foreach (var container in content.GetItemsSnapshot().OfType<ISequenceContainer>()) {
            Append(container, converter, text, depth);
        }
    }
}
