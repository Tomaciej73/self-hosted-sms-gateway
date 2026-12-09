using System.Text;
using SmsGateway.Domain;

namespace SmsGateway.Application.Queue;

public readonly record struct SmsSegmentEstimate(SmsEncoding Encoding, int Count);

public static class SmsSegments
{
    // 3GPP TS 23.038 default alphabet and extension table.
    private const string Basic =
        "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡" +
        "ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";
    private const string Extended = "\f^{}\\[~]|€";

    public static SmsSegmentEstimate Estimate(string text)
    {
        var gsm = text.All(character => Basic.Contains(character) || Extended.Contains(character));
        if (gsm)
        {
            var widths = text.Select(character => Extended.Contains(character) ? 2 : 1);
            return new(SmsEncoding.Gsm7, CountParts(widths, 160, 153));
        }

        return new(SmsEncoding.Unicode, CountParts(
            text.EnumerateRunes().Select(rune => rune.Utf16SequenceLength), 70, 67));
    }

    public static string TransliteratePolish(string text)
    {
        const string polish = "ąćęłńóśźżĄĆĘŁŃÓŚŹŻ";
        const string latin = "acelnoszzACELNOSZZ";
        return string.Create(text.Length, text, (output, input) =>
        {
            for (var index = 0; index < input.Length; index++)
            {
                var replacement = polish.IndexOf(input[index]);
                output[index] = replacement < 0 ? input[index] : latin[replacement];
            }
        });
    }

    private static int CountParts(IEnumerable<int> widths, int singleLimit, int multiLimit)
    {
        var units = widths.ToArray();
        if (units.Length == 0)
            return 0;
        if (units.Sum() <= singleLimit)
            return 1;
        var count = 1;
        var part = 0;
        foreach (var width in units)
        {
            if (part + width > multiLimit)
            {
                count++;
                part = 0;
            }
            part += width;
        }
        return count;
    }
}
