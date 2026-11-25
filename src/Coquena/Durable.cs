namespace Coquena;

// Single point for durable writes. The product always flushes to the device; the
// managed test runner turns it off because its crash tests interrupt processes,
// which never loses data already handed to the operating system.
internal static class Durable
{
    internal static bool FlushToDisk = true;

    internal static void Flush(FileStream stream) => stream.Flush(FlushToDisk);
}
