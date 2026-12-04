namespace Tidy.Core;

/// <summary>Small helpers for wording counts the way a person would ("1 file", "3 files"), never "file(s)".</summary>
public static class Words
{
    /// <summary>"1 file", "3 files"; pass <paramref name="plural"/> for irregular nouns ("1 copy", "2 copies").</summary>
    public static string Count(int n, string noun, string? plural = null) =>
        n == 1 ? $"1 {noun}" : $"{n} {plural ?? noun + "s"}";

    /// <summary>"was" or "were" to agree with <paramref name="n"/>.</summary>
    public static string WasWere(int n) => n == 1 ? "was" : "were";
}
