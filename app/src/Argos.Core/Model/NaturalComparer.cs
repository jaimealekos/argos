using System.Collections.Generic;

namespace Argos.Core.Model;

/// <summary>
/// Ordena nombres como lo haría una persona: "ROL-2" antes que "ROL-10",
/// comparando las rachas de dígitos por valor y sin distinguir mayúsculas.
/// </summary>
public sealed class NaturalComparer : IComparer<string>
{
    /// <summary>Instancia única y sin estado.</summary>
    public static NaturalComparer Instance { get; } = new();

    private NaturalComparer() { }

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        int i = 0, j = 0;

        while (i < x.Length && j < y.Length)
        {
            if (IsAsciiDigit(x[i]) && IsAsciiDigit(y[j]))
            {
                int result = CompareDigitRuns(x, ref i, y, ref j);
                if (result != 0)
                    return result;
                continue;
            }

            int character = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
            if (character != 0)
                return character;

            i++;
            j++;
        }

        return (x.Length - i) - (y.Length - j);
    }

    /// <summary>
    /// Compara dos rachas de dígitos por valor numérico sin convertirlas a
    /// entero: un nombre puede traer muchas cifras y no tiene por qué caber.
    /// </summary>
    private static int CompareDigitRuns(string left, ref int i, string right, ref int j)
    {
        int leftStart = i, rightStart = j;
        while (i < left.Length && IsAsciiDigit(left[i])) i++;
        while (j < right.Length && IsAsciiDigit(right[j])) j++;

        int leftRunLength = i - leftStart;
        int rightRunLength = j - rightStart;

        int leftDigits = leftStart;
        while (leftDigits < i - 1 && left[leftDigits] == '0') leftDigits++;
        int rightDigits = rightStart;
        while (rightDigits < j - 1 && right[rightDigits] == '0') rightDigits++;

        int leftLength = i - leftDigits;
        int rightLength = j - rightDigits;

        if (leftLength != rightLength)
            return leftLength - rightLength;

        for (int k = 0; k < leftLength; k++)
        {
            int digit = left[leftDigits + k] - right[rightDigits + k];
            if (digit != 0)
                return digit;
        }

        // Mismo valor: desempata quien tenga menos ceros a la izquierda.
        return leftRunLength - rightRunLength;
    }

    /// <summary>Dígito ASCII; char.IsDigit aceptaría dígitos Unicode.</summary>
    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';
}
