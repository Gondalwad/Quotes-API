using System.Diagnostics;

namespace QuotesApi.Observability;
public static class Telemetry
{
    public static readonly ActivitySource Source =
        new ActivitySource("QuotesApi");
}