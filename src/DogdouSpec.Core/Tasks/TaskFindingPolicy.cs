using System.Xml.Linq;
using DogdouSpec.Core.Diagnostics;

namespace DogdouSpec.Core.Tasks;

internal static class TaskFindingPolicy
{
    internal static IEnumerable<XElement> ActiveFindings(XElement task) =>
        (task.Element("records")?.Elements("record") ?? Enumerable.Empty<XElement>())
        .Where(r => (string?)r.Attribute("kind") == "finding" &&
                    (string?)r.Attribute("status") == "active");

    internal static Diagnostic? ValidateDisposition(XElement task, string document)
    {
        var findings = ActiveFindings(task).Select(r => (string?)r.Attribute("id") ?? "unknown").ToArray();
        return findings.Length == 0 ? null : Diagnostic.Error(
            DiagnosticCodes.TaskActiveFindingBlocksCompletion,
            $"Cannot dispose task '{(string?)task.Attribute("id")}': unresolved active findings remain ({string.Join(", ", findings)}). Explicitly resolve them before or in the same disposition request.",
            document);
    }
}
