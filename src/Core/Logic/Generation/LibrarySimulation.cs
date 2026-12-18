using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.Runtime;

namespace TiaMcp.Logic.Generation
{
    /// <summary>
    /// The optional plant-model template of a component-library block. A component is a PlcPlantModel component whose tag fields hold
    /// {"pin":"Name"}; smoke steps are scenario steps whose tag names are pin names.
    /// </summary>
    internal static class LibrarySimulation
    {
        private static readonly string[] StepValues = { "write", "waitUntil", "assert" };

        // Copies a component template, replaces each pin by its tag and adds the component id.
        internal static JsonObject Component(JsonObject template, string id, Func<string, string> tag)
        {
            var component = new JsonObject { ["id"] = id };
            foreach (var field in template)
                component[field.Key] = Pin(field.Value) is { } pin ? JsonValue.Create(tag(pin)) : field.Value?.DeepClone();
            return component;
        }

        internal static JsonObject Step(JsonObject template, Func<string, string> tag)
        {
            var step = new JsonObject();
            foreach (var field in template)
            {
                if (!StepValues.Contains(field.Key)) { step[field.Key] = field.Value?.DeepClone(); continue; }
                var values = new JsonObject();
                foreach (var value in field.Value!.AsObject()) values[tag(value.Key)] = value.Value?.DeepClone();
                step[field.Key] = values;
            }
            return step;
        }

        internal static IEnumerable<string> Pins(JsonObject component) => component.Select(f => Pin(f.Value)).OfType<string>();

        internal static IEnumerable<string> StepPins(JsonObject step) => step.Where(f => StepValues.Contains(f.Key))
            .SelectMany(f => f.Value!.AsObject()).Select(value => value.Key);

        internal static string? Pin(JsonNode? value) => value is JsonObject reference && reference.Count == 1 ? (string?)reference["pin"] : null;

        /// <summary>Returns the reason the template cannot be used with the pins of its block, or null.</summary>
        internal static string? Check(JsonElement simulation, IEnumerable<string> inputs, IEnumerable<string> outputs, IEnumerable<string> inOuts)
        {
            var template = JsonNode.Parse(simulation.GetRawText())!.AsObject();
            var read = new HashSet<string>(outputs, StringComparer.OrdinalIgnoreCase);
            var driven = new HashSet<string>(inputs, StringComparer.OrdinalIgnoreCase);
            var settable = new HashSet<string>(driven.Concat(inOuts), StringComparer.OrdinalIgnoreCase);
            var known = new HashSet<string>(settable.Concat(read), StringComparer.OrdinalIgnoreCase);
            var modelled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var components = template["components"]!.AsArray().Select(c => c!.AsObject()).ToArray();
            foreach (var component in components)
            {
                foreach (var pin in Pins(component)) if (!known.Contains(pin)) return "simulation pin " + pin + " is not a pin of the block.";
                if (component.Any(f => f.Value is JsonValue value && value.TryGetValue<string>(out var text) && text.IndexOf(PinMark) >= 0))
                    return "a text of the simulation contains a control character.";
                if (component.ContainsKey("id")) return "a simulation component has an id; the tool adds it.";
            }
            PlcPlantModel.Definition model;
            try
            {
                model = new PlcPlantModel.Definition(new JsonObject { ["cycleMs"] = 1, ["components"] = new JsonArray(components
                    .Select((c, i) => (JsonNode)Component(c, "component" + i, pin => Dummy(pin))).ToArray()) });
            }
            catch (ArgumentException ex) { return "its simulation is not a valid plant model: " + ex.Message.Replace(Dummy(""), ""); }
            foreach (var tag in model.BoundTags)
            {
                if (!tag.StartsWith(Dummy(""), StringComparison.Ordinal))
                    return "simulation tag " + tag + " must be given as a pin, for example {\"pin\":\"Run\"}.";
                string pin = tag.Substring(Dummy("").Length);
                if (model.InputTags.Contains(tag) && !read.Contains(pin)) return "the simulation reads " + pin + ", which is not an out pin.";
                if (model.OutputTags.Contains(tag) && !modelled.Add(pin)) return "the simulation drives " + pin + " twice.";
                if (model.OutputTags.Contains(tag) && !driven.Contains(pin)) return "the simulation drives " + pin + ", which is not an in pin.";
            }
            if (template["smoke"] is not JsonArray smoke) return null;
            foreach (var step in smoke.Select(s => s!.AsObject()))
            {
                foreach (var pin in StepPins(step)) if (!known.Contains(pin)) return "smoke pin " + pin + " is not a pin of the block.";
                if (step["write"] is JsonObject writes)
                    foreach (var pin in writes.Select(w => w.Key))
                        if (!settable.Contains(pin) || modelled.Contains(pin))
                            return "a smoke step writes " + pin + ", which the block or the simulation sets itself.";
            }
            try
            {
                PlcSimAdvancedLogic.ParseScenario(new JsonObject { ["instance"] = "check", ["mode"] = "singleStep",
                    ["steps"] = new JsonArray(smoke.Select(s => (JsonNode)Step(s!.AsObject(), pin => Dummy(pin))).ToArray()) }.ToJsonString());
            }
            catch (ArgumentException ex) { return "its smoke steps are not valid scenario steps: " + ex.Message.Replace(Dummy(""), ""); }
            return null;
        }

        // A control character no literal of a template may contain, so a literal is never taken for a pin.
        private const char PinMark = '\u0001';
        private static string Dummy(string pin) => PinMark + pin;
    }
}
