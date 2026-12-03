using System.Text;

namespace BookSpeaker.Formats;

/// <summary>
/// Регистрация провайдера кодовых страниц (Windows-1251, KOI8-R, CP866 и др.) для .NET.
/// </summary>
public static class EncodingRegistration
{
    private static int _registered;

    public static void EnsureRegistered()
    {
        if (Interlocked.CompareExchange(ref _registered, 1, 0) == 0)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
    }
}
