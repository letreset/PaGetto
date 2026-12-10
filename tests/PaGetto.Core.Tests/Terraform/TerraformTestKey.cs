namespace PaGetto.Core.Tests.Terraform;

/// <summary>
/// An OpenPGP public key made for these tests only (RSA 2048, version 4), whose key id is
/// <see cref="KeyId"/>.
/// </summary>
public static class TerraformTestKey
{
    public const string KeyId = "499187C9EE3F7558";

    public const string AsciiArmor = """
-----BEGIN PGP PUBLIC KEY BLOCK-----

mQENBGsaqaUBCACsSL6D8ZrFmVxU5ICRu4edsxt6ocgqJBD4GoIsMuUyU4qk70+u
aZXOp+h8HiLc+cgi4lO9P5TT4iNMlXH2UOxgGegLZirTqXEeGK3/qk89QFV0rcSK
Y8YTUabxC92y3/AgyX1TRbyPfOKngpL+YsCv0wDzLa9fKN1s6aagLZk9LutyFw3t
+7cua3qjldTOs6C/A1g2n9naU1DQ/D7D6UZy8qmUpTWXMFhab4OJ21qwCPKrNWnU
kQiWmtI5cuyNTwOltHIsLTYTt84dRAKj486sluIPsAcIAeIlNT9UgJ2EBLyAeDW9
LG4lFnIBDOfiC0ylIDob+AQ3bTkpuKP+XCmFABEBAAG0I1BhR2V0dG8gVGVzdCA8
dGVzdEBleGFtcGxlLmludmFsaWQ+iQFOBBMBCgA4FiEEIn99pQWbh1aFKSETSZGH
ye4/dVgFAmsaqaUCGwMFCwkIBwIGFQoJCAsCBBYCAwECHgECF4AACgkQSZGHye4/
dVgkzQf8DLLlMpjZCpfoxObQdd+hU3nf97wYms0Eni0NR3HBfzAUhWBx7ZNvPxQt
5K0swRYI9TEdrgidjQCWtuithTyjZVXkU3FF4hhLmShCUreAbw4iho92XnXz6BFS
ReLVDkYkW0fVjO7uafKhwy+VzMKJIJCPoCA5op+PIH++PVxLLmr7XD0IPyivqTmI
LJiL8YP2ghqiUz39r7mWOYcMA95ymH7+0GUBrt5zs1tb1jdCpufh22O7UfsQ3vAc
U7Pudk9NcxD6zWHTZTCpYFlBBR4VudcQthjD/RPIfH2MP0ZuSK3w7ZoED71ab0RC
iGDgPoPf9b+MAOQvBBUU/utpADtJTA==
=4yHH
-----END PGP PUBLIC KEY BLOCK-----
""";
}
