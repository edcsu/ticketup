using System.Security.Cryptography;

namespace TicketUp.SharedKernel;

public static class Tokens
{
    // No 0/O or 1/I/L, so people can read codes aloud and type them.
    private const string Letters = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public static string Create(int length) => RandomNumberGenerator.GetString(Letters, length);
}
