using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.GameKit;
using Re.Product;

namespace Re.SandboxLab;

// Only the built-in chain fixture is accepted. Index i requires i+1. The last item has no master.
internal static class SortExperiment
{
    private static int[] Sort(int[] masters)
    {
        string[] ids = Enumerable.Range(0, masters.Length)
            .Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
        var entries = new ContentSortEntry[masters.Length];
        for (var i = 0; i < masters.Length; i++)
        {
            if (masters[i] != (i == masters.Length - 1 ? -1 : i + 1))
                throw new InvalidDataException("Unexpected graph.");
            entries[i] = new ContentSortEntry(ids[i], masters[i] < 0 ? [] : [ids[masters[i]]]);
        }
        var plan = ContentSortPlanner.Plan("lab", entries);
        if (!plan.CanApply)
            throw new InvalidDataException("Fixture graph rejected.");
        return plan.Order.Select(id => int.Parse(id, CultureInfo.InvariantCulture)).ToArray();
    }

    public static void Reference(int size)
    {
        if (size is not (1000 or 10000))
            throw new InvalidDataException();
        var input = Enumerable.Range(1, size).ToArray();
        input[^1] = -1;
        var expected = Enumerable.Range(0, size).Reverse().ToArray();
        while (Console.ReadLine() == "sort")
        {
            var start = Stopwatch.GetTimestamp();
            if (!Sort(input).SequenceEqual(expected))
                throw new InvalidDataException();
            Console.WriteLine(Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static int[] ReadFrame(Stream input)
    {
        Span<byte> header = stackalloc byte[4];
        input.ReadExactly(header);
        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is < 1 or > 65536)
            throw new InvalidDataException("Frame size.");
        var body = new byte[length];
        input.ReadExactly(body);
        return JsonSerializer.Deserialize(body, Wire.Default.Int32Array) ?? throw new InvalidDataException();
    }

    private static void WriteFrame(Stream output, int[] values)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(values, Wire.Default.Int32Array);
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, body.Length);
        output.Write(header);
        output.Write(body);
        output.Flush();
    }

    public static void Run(bool prime)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        // Warm only the transport. No graph, planner or guest code before assignment.
        if (prime)
        {
            using var synthetic = new MemoryStream();
            WriteFrame(synthetic, new int[1000]);
            synthetic.Position = 0;
            _ = ReadFrame(synthetic);
        }
        if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Re.GameKit"))
            throw new InvalidOperationException("Unexpected planner preload.");
        WriteFrame(output, [1]);
        var header = ReadFrame(input);
        if (header is not [1000 or 10000, >= 1 and <= 100])
            throw new InvalidDataException("Invalid invocation.");
        var graph = new int[header[0]];
        var position = 0;
        for (var i = 0; i < header[1]; i++)
        {
            var chunk = ReadFrame(input);
            if (chunk.Length == 0 || chunk.Length > graph.Length - position)
                throw new InvalidDataException();
            chunk.CopyTo(graph, position);
            position += chunk.Length;
            WriteFrame(output, [position]);
        }
        if (position != graph.Length)
            throw new InvalidDataException();
        var order = Sort(graph);
        if (!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Re.GameKit"))
            throw new InvalidOperationException("Missing positive activation control.");
        WriteFrame(output, order);
    }
}

[JsonSerializable(typeof(int[]))]
internal partial class Wire : JsonSerializerContext;
