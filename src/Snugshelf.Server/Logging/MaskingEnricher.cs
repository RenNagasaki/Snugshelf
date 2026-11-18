using Serilog.Core;
using Serilog.Events;

namespace Snugshelf.Server.Logging;

/// <summary>
/// Wendet <see cref="LogMasking"/> auf jede Text-Eigenschaft eines Log-Events an, auch in Strukturen und Listen.
/// So sind auch Logs von ASP.NET selbst (z. B. „Request starting … {Path}{QueryString}“ auf Debug) abgedeckt.
/// </summary>
public sealed class MaskingEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        foreach (var (name, value) in logEvent.Properties.ToList())
        {
            var masked = MaskValue(value);
            if (!ReferenceEquals(masked, value))
                logEvent.AddOrUpdateProperty(new LogEventProperty(name, masked));
        }
    }

    private static LogEventPropertyValue MaskValue(LogEventPropertyValue value)
    {
        switch (value)
        {
            case ScalarValue { Value: string text }:
                var masked = LogMasking.Apply(text);
                return masked == text ? value : new ScalarValue(masked);
            case ScalarValue { Value: Uri uri }:
                var maskedUri = LogMasking.Apply(uri.OriginalString);
                return maskedUri == uri.OriginalString ? value : new ScalarValue(maskedUri);
            case SequenceValue sequence:
                var items = sequence.Elements.Select(MaskValue).ToList();
                return items.SequenceEqual(sequence.Elements) ? value : new SequenceValue(items);
            case StructureValue structure:
                var props = structure.Properties.Select(p => new LogEventProperty(p.Name, MaskValue(p.Value))).ToList();
                return props.Select(p => p.Value).SequenceEqual(structure.Properties.Select(p => p.Value))
                    ? value
                    : new StructureValue(props, structure.TypeTag);
            case DictionaryValue dictionary:
                var entries = dictionary.Elements
                    .Select(entry => new KeyValuePair<ScalarValue, LogEventPropertyValue>(entry.Key, MaskValue(entry.Value)))
                    .ToList();
                return entries.Select(e => e.Value).SequenceEqual(dictionary.Elements.Select(e => e.Value))
                    ? value
                    : new DictionaryValue(entries);
            default:
                return value;
        }
    }
}
