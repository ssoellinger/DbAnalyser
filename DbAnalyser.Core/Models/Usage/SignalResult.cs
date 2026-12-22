namespace DbAnalyser.Models.Usage;

/// <param name="IsMeasured">True if the database counted the use reliably. Names, references and forgotten statistics are only hints.</param>
public record SignalResult(
    string ObjectName,
    string ObjectType,
    double Weight,
    string Evidence,
    bool IsMeasured = false);
