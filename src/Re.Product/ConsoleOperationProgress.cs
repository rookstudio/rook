        _live = live ?? !Console.IsErrorRedirected;
            var line = Format(value, throughput);
                Draw(line);
                if (value.Status is not OperationStatus.Running)
            if (value.Status is not OperationStatus.Running)
                _writer.WriteLine(line);
    private void Draw(string line)
        if (line.Length < _lastWidth)
            _writer.Write(new string(' ', _lastWidth - line.Length));
        _lastWidth = line.Length;
    public static string Format(OperationProgress progress, OperationThroughput throughput)
        var percent = ((int)Math.Round(Math.Clamp(progress.Fraction, 0, 1) * 100))
            .ToString(CultureInfo.InvariantCulture);
        var parts = new List<string> { $"{stage} {percent}%" };
        else if (progress.Status is not OperationStatus.Running)
            parts.Add(progress.Status.ToString().ToLowerInvariant());
            parts.Add(item);