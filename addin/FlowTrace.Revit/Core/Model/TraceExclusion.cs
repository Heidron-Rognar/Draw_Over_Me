namespace FlowTrace.Core.Model
{
    /// <summary>Something we deliberately did not build, with the reason. Never silently dropped.</summary>
    public sealed class TraceExclusion
    {
        public string SourceId { get; set; }
        public string Layer { get; set; }
        public TraceSystem System { get; set; }
        public string Reason { get; set; }
        public double LengthMm { get; set; }
        public TracePoint A { get; set; }
        public TracePoint B { get; set; }

        public TraceExclusion Clone()
        {
            return new TraceExclusion
            {
                SourceId = SourceId,
                Layer = Layer,
                System = System,
                Reason = Reason,
                LengthMm = LengthMm,
                A = A,
                B = B
            };
        }
    }
}
