using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Samples = System.Collections.Generic.IReadOnlyDictionary<string, (string Type, object? Value)>;
using static TiaMcp.Logic.Runtime.PlcSimAdvancedLogic;

namespace TiaMcp.Logic.Runtime
{
#if TIA_PLCSIM_COMPONENT
    internal
#else
    public
#endif
    sealed class PlcPlantModel
    {
        public sealed class Definition
        {
            private readonly List<Component> components = new List<Component>();
            public IReadOnlyList<string> BoundTags { get; }
            public IReadOnlyList<string> InputTags { get; }
            public IReadOnlyList<string> OutputTags { get; }
            public int BoundTagCount { get; }
            public IEnumerable<string> Ids => components.Select(c => c.Id);
            public int ComponentCount => components.Count;
            public int CycleMs { get; }

            public Definition(JsonNode? node)
            {
                var model = new Fields(node);
                CycleMs = model.Integer("cycleMs", 1, 10000);
                if (!(model.Take("components") is JsonArray items) || items.Count < 1 || items.Count > 32)
                    throw Invalid("components must contain 1..32 components.");
                model.Finish();
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var outputs = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in items)
                {
                    var fields = new Fields(item);
                    string? kind = fields.Take("kind") is JsonValue v && v.TryGetValue<string>(out var name) ? name : null;
                    Component component = kind switch
                    {
                        "feedback" => new Feedback(fields), "cylinder" => new Cylinder(fields),
                        "lag" => new Lag(fields), "profidrive" => new Profidrive(fields), _ => throw Invalid("Unknown component kind.")
                    };
                    fields.Finish();
                    if (!ids.Add(component.Id)) throw Invalid("Duplicate component id '" + component.Id + "'.");
                    foreach (string tag in fields.Outputs)
                        if (!outputs.Add(tag)) throw Invalid("Duplicate model output tag '" + tag + "'.");
                    components.Add(component);
                }
                InputTags = components.SelectMany(c => c.Fields.Inputs).Distinct(StringComparer.Ordinal).ToArray();
                OutputTags = outputs.ToArray();
                BoundTags = InputTags.Concat(OutputTags).Distinct(StringComparer.Ordinal).ToArray();
                // Shared readers need a single sample. A symbol both sampled and driven consumes a read and a write.
                BoundTagCount = InputTags.Count + outputs.Count;
                if (BoundTagCount > 64) throw Invalid("plantModel exceeds 64 bound tags.");
            }

            public void ValidateFault(string id, string mode)
            {
                var component = components.Find(c => c.Id == id);
                if (component == null || !(mode == "none" || component.AllowsFault(mode)))
                    throw new InvalidScenarioFieldException("Unknown component or unsupported fault '" + mode + "' for '" + id + "'.");
            }

            public PlcPlantModel Create() => new PlcPlantModel(this, components.Select(c => c.NewRun()).ToArray());
        }

        private static InvalidScenarioFieldException Invalid(string reason) => new InvalidScenarioFieldException(reason, "plantModel");

        // Parsing consumes exactly the fields belonging to the selected kind (and lag mode).
        private sealed class Fields
        {
            private readonly JsonObject obj;
            private readonly HashSet<string> remaining;
            public readonly List<string> Inputs = new List<string>();
            public readonly List<string> Outputs = new List<string>();

            public Fields(JsonNode? node)
            {
                obj = node as JsonObject ?? throw Invalid("Expected a plant model object.");
                remaining = new HashSet<string>(obj.Select(p => p.Key), StringComparer.Ordinal);
            }

            public JsonNode? Take(string key) { remaining.Remove(key); return obj[key]; }
            public void Finish()
            {
                if (remaining.Count != 0) throw Invalid("Unexpected plant model field '" + remaining.First() + "'.");
            }

            public string Name(string key, int? max = null)
            {
                if (!(Take(key) is JsonValue v) || !v.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
                    throw Invalid(key + " must be nonblank text.");
                if (max.HasValue && text.Length > max.Value) throw Invalid(key + " exceeds " + max.Value + " characters.");
                return text.Trim();
            }

            public string Choice(string key, string first, string second, string? fallback = null)
            {
                if (fallback != null && !obj.ContainsKey(key)) return fallback;
                if (Take(key) is JsonValue v && v.TryGetValue<string>(out var text) && (text == first || text == second)) return text;
                throw Invalid(key + " must be " + first + " or " + second + ".");
            }

            public string Tag(string key, bool output = false)
            {
                var tag = Name(key);
                (output ? Outputs : Inputs).Add(tag);
                return tag;
            }

            public string? OptionalTag(string key, bool output = false) => obj.ContainsKey(key) ? Tag(key, output) : null;

            public int Integer(string key, int min, int max = int.MaxValue, int? fallback = null)
            {
                if (fallback.HasValue && !obj.ContainsKey(key)) return fallback.Value;
                if (Take(key) is JsonValue v && v.TryGetValue<int>(out int number) && number >= min && number <= max) return number;
                throw Invalid(key + " must be an integer in " + min + ".." + max + ".");
            }

            public double Number(string key, double? fallback = null)
            {
                if (fallback.HasValue && !obj.ContainsKey(key)) return fallback.Value;
                if (Take(key) is JsonValue v && v.TryGetValue<double>(out double number) && IsFiniteConvertedValue(number)) return number;
                throw Invalid(key + " must be a finite number.");
            }

            public bool Boolean(string key)
            {
                if (!obj.ContainsKey(key)) return false;
                if (Take(key) is JsonValue v && v.TryGetValue<bool>(out bool flag)) return flag;
                throw Invalid(key + " must be a boolean.");
            }
        }

        private abstract class Component(Fields fields)
        {
            public Fields Fields { get; } = fields;
            public string Id { get; } = fields.Name("id", 64);
            public abstract string Kind { get; }
            public string Fault { get; private set; } = "none";
            public abstract JsonObject State { get; }
            public abstract bool AllowsFault(string mode);
            public virtual void SetFault(string mode) => Fault = mode;
            public abstract bool Accepts(string type);
            public abstract void Advance(int ms, Samples samples, Action<string?, object> emit);

            // The parsed fields are read-only after construction. Each run owns all mutable component state (scalar fields).
            public Component NewRun() => (Component)MemberwiseClone();
        }

        private readonly Definition definition;
        private readonly Component[] components;
        private readonly Dictionary<string, object> previous = new Dictionary<string, object>(StringComparer.Ordinal);
        public bool Initialized { get; private set; }
        public IReadOnlyList<string> TagsToRead => Initialized ? definition.InputTags : definition.BoundTags;

        private PlcPlantModel(Definition definition, Component[] components)
        {
            this.definition = definition;
            this.components = components;
        }

        public void SetFault(string id, string mode)
        {
            definition.ValidateFault(id, mode);
            components.First(c => c.Id == id).SetFault(mode);
        }

        public JsonObject Data => new JsonObject { ["components"] = new JsonArray(components.Select(c => (JsonNode)new JsonObject
            { ["id"] = c.Id, ["kind"] = c.Kind, ["fault"] = c.Fault, ["state"] = c.State }).ToArray()) };

        public IReadOnlyList<KeyValuePair<string, object>> Advance(Samples samples)
        {
            if (!Initialized)
                foreach (var component in components)
                    foreach (var tag in component.Fields.Inputs.Concat(component.Fields.Outputs))
                        if (!component.Accepts(samples[tag].Type))
                            throw new InvalidOperationException("Tag '" + tag + "' has unsupported " + component.Kind + " type " + samples[tag].Type + ".");
            var writes = new List<KeyValuePair<string, object>>();
            void Emit(string? tag, object value)
            {
                if (tag == null || previous.TryGetValue(tag, out var before) && Equals(before, value)) return;
                previous[tag] = value;
                writes.Add(new KeyValuePair<string, object>(tag, value));
            }
            foreach (var component in components) component.Advance(Initialized ? definition.CycleMs : 0, samples, Emit);
            Initialized = true;
            return writes;
        }

        private sealed class Feedback(Fields fields) : Component(fields)
        {
            private readonly string command = fields.Tag("command");
            private readonly string feedback = fields.Tag("feedback", output: true);
            private readonly int onDelay = fields.Integer("onDelayMs", 0, fallback: 0);
            private readonly int offDelay = fields.Integer("offDelayMs", 0, fallback: 0);
            private readonly bool invert = fields.Boolean("invert");
            private long elapsed;
            private bool settled;
            private bool Value => Fault == "stuckOn" || Fault != "stuckOff" && settled;
            public override string Kind => "feedback";
            public override JsonObject State => new JsonObject { ["feedback"] = Value };
            public override bool AllowsFault(string mode) => mode == "stuckOff" || mode == "stuckOn";
            public override bool Accepts(string type) => type == "Bool";
            public override void Advance(int ms, Samples samples, Action<string?, object> emit)
            {
                bool requested = (bool)samples[command].Value! ^ invert;
                if (ms == 0) settled = requested;
                if (requested == settled) elapsed = 0;
                else if ((elapsed += ms) >= (requested ? onDelay : offDelay)) { settled = requested; elapsed = 0; }
                emit(feedback, Value);
            }
        }

        private sealed class Cylinder : Component
        {
            private readonly string extend;
            private readonly string? retract, extendedSensor, retractedSensor;
            private readonly int travel;
            private int position;
            private bool Extended => Fault == "bothSensors" || Fault != "sensorLost" && position == travel;
            private bool Retracted => Fault == "bothSensors" || Fault != "sensorLost" && position == 0;
            public override string Kind => "cylinder";
            public override JsonObject State => new JsonObject { ["positionMs"] = position, ["extended"] = Extended, ["retracted"] = Retracted };
            public override bool AllowsFault(string mode) => mode == "jammed" || mode == "sensorLost" || mode == "bothSensors";
            public override bool Accepts(string type) => type == "Bool";
            public Cylinder(Fields fields) : base(fields)
            {
                extend = fields.Tag("extend");
                retract = fields.OptionalTag("retract");
                extendedSensor = fields.OptionalTag("extendedSensor", output: true);
                retractedSensor = fields.OptionalTag("retractedSensor", output: true);
                if (extendedSensor == null && retractedSensor == null) throw Invalid("A cylinder requires at least one sensor.");
                travel = fields.Integer("travelMs", 1);
                position = fields.Choice("initial", "retracted", "extended", "retracted") == "extended" ? travel : 0;
            }
            public override void Advance(int ms, Samples samples, Action<string?, object> emit)
            {
                bool forward = (bool)samples[extend].Value!;
                bool reverse = retract == null ? !forward : (bool)samples[retract].Value!;
                if (Fault != "jammed" && forward != reverse)
                    position = forward ? position + Math.Min(ms, travel - position) : Math.Max(0, position - ms);
                emit(extendedSensor, Extended);
                emit(retractedSensor, Retracted);
            }
        }

        private sealed class Lag : Component
        {
            private readonly string input, output;
            private readonly double gain, rate, min, max;
            private readonly int timeConstant;
            private double value;
            public override string Kind => "lag";
            public override JsonObject State => new JsonObject { ["value"] = value };
            public override bool AllowsFault(string mode) => mode == "frozen";
            public override bool Accepts(string type) => type is "Int16" or "Int32" or "UInt16" or "Float" or "Double";
            public Lag(Fields fields) : base(fields)
            {
                input = fields.Tag("input");
                output = fields.Tag("output", output: true);
                if (fields.Choice("mode", "firstOrder", "integrator") == "firstOrder") timeConstant = fields.Integer("timeConstantMs", 1);
                else rate = fields.Number("ratePerSecond");
                gain = fields.Number("gain", 1);
                min = fields.Number("min", double.NegativeInfinity);
                max = fields.Number("max", double.PositiveInfinity);
                if (min > max) throw Invalid("lag min must be <= max.");
                value = Math.Max(min, Math.Min(max, fields.Number("initial", 0)));
            }
            public override void Advance(int ms, Samples samples, Action<string?, object> emit)
            {
                if (ms > 0 && Fault != "frozen")
                {
                    double u = Convert.ToDouble(samples[input].Value, CultureInfo.InvariantCulture);
                    double delta = timeConstant > 0 ? (gain * u - value) * (1 - Math.Exp(-(double)ms / timeConstant)) : gain * u * rate * ms / 1000;
                    double next = Math.Max(min, Math.Min(max, value + delta));
                    if (!IsFiniteConvertedValue(next)) throw new InvalidOperationException("Non-finite model output for tag '" + output + "'.");
                    value = next;
                }
                double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
                try
                {
                    object typed = samples[output].Type switch
                    {
                        "Int16" => (object)checked((short)rounded), "Int32" => (object)checked((int)rounded), "UInt16" => (object)checked((ushort)rounded),
                        "Float" => (object)(float)value, _ => value
                    };
                    if (!IsFiniteConvertedValue(typed)) throw new OverflowException();
                    emit(output, typed);
                }
                catch (OverflowException ex) { throw new InvalidOperationException("Model output exceeds the range of tag '" + output + "'.", ex); }
            }
        }

        private sealed class Profidrive(Fields fields) : Component(fields)
        {
            private readonly string stw1 = fields.Tag("stw1");
            private readonly string zsw1 = fields.Tag("zsw1", output: true);
            private readonly string? nsoll = fields.OptionalTag("nsoll");
            private readonly string? nist = fields.OptionalTag("nist", output: true);
            private readonly int rampMs = fields.Integer("rampMs", 1);
            private int state = 1, status = 0x40;
            private int accepted;
            private bool latched, previousAck;
            // Store speed times rampMs so whole cycles land exactly on a target even when the per-cycle increment is fractional.
            private double speedTimesRampMs;
            private double Speed => speedTimesRampMs / rampMs;
            private int target;
            private int RoundedSpeed => (int)Math.Round(Speed, MidpointRounding.AwayFromZero);
            public override string Kind => "profidrive";
            public override JsonObject State => new JsonObject { ["state"] = latched ? "fault" : "S" + state, ["zsw1"] = status, ["nist"] = RoundedSpeed };
            public override bool Accepts(string type) => type == "Int16" || type == "UInt16";
            public override bool AllowsFault(string mode) => mode == "fault" || mode == "noResponse";
            public override void SetFault(string mode)
            {
                base.SetFault(mode);
                if (mode == "fault")
                {
                    latched = true;
                    state = 1;
                    status = ComputeStatus((status & 0x200) != 0);
                }
            }

            public override void Advance(int ms, Samples samples, Action<string?, object> emit)
            {
                int control = Convert.ToInt32(samples[stw1].Value, CultureInfo.InvariantCulture);
                bool plc = (control & 0x400) != 0;
                bool ack = (control & 0x80) != 0;
                bool rising = plc && ack && !previousAck;
                // After initialization, an unresponsive drive accepts no control word, but the acknowledge baseline still follows the PLC.
                if (ms == 0 || plc) previousAck = ack;
                if (plc && (ms == 0 || Fault != "noResponse")) accepted = control;
                if (Fault == "noResponse") return;
                if (ms > 0 && plc)
                {
                    if (latched) { if (Fault == "none" && rising) latched = false; }
                    else if ((control & 6) != 6) state = 1;
                    else if ((control & 1) == 0) state = 2;
                    else if (state == 2) state = 3;
                    else if (state >= 3) state = (control & 8) == 0 ? 3 : 4;
                }
                if (state != 4) target = 0;
                else if (plc)
                    target = (control & 0x50) == 0x50 && nsoll != null
                        ? unchecked((short)Convert.ToInt32(samples[nsoll].Value, CultureInfo.InvariantCulture)) : 0;
                if (ms > 0 && (latched || plc && (control & 0x20) != 0))
                {
                    double end = (double)target * rampMs;
                    double change = 16384.0 * ms;
                    speedTimesRampMs = speedTimesRampMs < end ? Math.Min(end, speedTimesRampMs + change) : Math.Max(end, speedTimesRampMs - change);
                }
                status = ComputeStatus(plc);
                emit(zsw1, Word(status, samples[zsw1].Type));
                if (nist != null) emit(nist, Word(RoundedSpeed, samples[nist].Type));
            }

            private int ComputeStatus(bool plc)
            {
                int word = (state == 1 ? 0x40 : state == 2 ? 1 : state == 3 ? 3 : 7) | (latched ? 8 : 0)
                    | ((accepted & 6) << 3) | (plc ? 0x200 : 0);
                if (state == 4 && Math.Abs(Speed - target) <= 256) word |= 0x100;
                if (state == 4 && Speed == target) word |= 0x400;
                return word;
            }

            private static object Word(int value, string type) => type == "Int16" ? (object)unchecked((short)value) : unchecked((ushort)value);
        }
    }
}
