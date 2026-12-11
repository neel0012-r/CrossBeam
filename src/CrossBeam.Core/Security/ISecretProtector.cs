namespace CrossBeam.Core.Security;

/// <summary>Abstracts at-rest encryption for bonded device records.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plainBytes);
    byte[] Unprotect(byte[] cipherBytes);
}
