namespace UPCD.App.Models;

public sealed record PcHealthFinding(
    string Title,
    string Severity,
    string Explanation,
    string Recommendation,
    int Occurrences);

public sealed record PcHealthAssessment(
    int? Score,
    string Status,
    string Summary,
    string Coverage,
    string Disclaimer,
    IReadOnlyList<PcHealthFinding> Findings);
