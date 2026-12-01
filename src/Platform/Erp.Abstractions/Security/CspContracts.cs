namespace Erp.Abstractions.Security;

/// <summary>
/// Feature interface for strongly-typed access to the CSP nonce.
/// This is shared between the Host middleware and Web components.
/// </summary>
public sealed class CspNonceFeature
{
    public string Nonce { get; }

    public CspNonceFeature(string nonce)
    {
        Nonce = nonce;
    }
}