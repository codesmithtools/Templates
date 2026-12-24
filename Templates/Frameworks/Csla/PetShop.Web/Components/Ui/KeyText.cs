// A key that's bytes or a GUID, as text: in a field (KeyField), a list and an address. Csla.cst wrote this file once:
// it's yours.
namespace PetShop.Web.Components.Ui;

public static class KeyText
{
    /// <summary>A value as it's shown: bytes as base64.</summary>
    public static string Of(object? value) => value is byte[] bytes ? Convert.ToBase64String(bytes) : value?.ToString() ?? "";

    /// <summary>Bytes in an address: base64url.</summary>
    public static string Address(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);

    /// <summary>Bytes from their text: base64, or base64url (an address's).</summary>
    public static bool TryBytes(string? text, out byte[] bytes)
    {
        string plain = (text ?? "").Trim().Replace('-', '+').Replace('_', '/').TrimEnd('=');
        bytes = new byte[plain.Length * 3 / 4];
        return plain.Length > 0 && Convert.TryFromBase64String(plain.PadRight((plain.Length + 3) / 4 * 4, '='), bytes, out int written) && written == bytes.Length;
    }
}
