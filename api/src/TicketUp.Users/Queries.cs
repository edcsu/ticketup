using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TicketUp.Users.Contracts;

namespace TicketUp.Users;

internal sealed class GetUsersHandler(UsersDbContext db) : IRequestHandler<GetUsersQuery, IReadOnlyDictionary<Guid, UserInfo>>
{
    public async Task<IReadOnlyDictionary<Guid, UserInfo>> Handle(GetUsersQuery request, CancellationToken ct)
        => request.Ids.Count == 0
            ? new Dictionary<Guid, UserInfo>()
            : await db.Users.AsNoTracking().Where(u => request.Ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.ToInfo(), ct);
}

internal sealed class FindUserByEmailHandler(UsersDbContext db, ILookupNormalizer normalizer) : IRequestHandler<FindUserByEmailQuery, UserInfo?>
{
    public async Task<UserInfo?> Handle(FindUserByEmailQuery request, CancellationToken ct)
    {
        var email = normalizer.NormalizeEmail(request.Email.Trim());
        return (await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.NormalizedEmail == email, ct))?.ToInfo();
    }
}
