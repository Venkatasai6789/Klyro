namespace Klyro.Core.Persistence;

/// <summary>
/// Abstraction for OS-backed encryption of persisted OAuth session tokens.
/// </summary>
public interface ITokenProtector
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] ciphertext);
}
