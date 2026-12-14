using System;

namespace Siemens.Engineering;

public sealed class EngineeringNotSupportedException : Exception
{
    public EngineeringNotSupportedException(string message) : base(message) { }
    public EngineeringNotSupportedException(string message, Exception? inner) : base(message, inner) { }
    public sealed class Detail
    {
        public string Text { get; set; } = "";
        public string DetailText { get; set; } = "";
    }
    public Detail MessageData { get; } = new();
    public Detail[] Details { get; set; } = Array.Empty<Detail>();
    public bool DetailsUnavailable { get; set; }
    public System.Collections.Generic.IReadOnlyList<Detail> DetailMessageData =>
        DetailsUnavailable ? throw new InvalidOperationException("Details unavailable") : Details;
}
