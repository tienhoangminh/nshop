using System.Security.Claims;
using nShop.Inventory.Application.Abstractions;
using nShop.Security.Abstractions;

namespace nShop.Inventory.Api.Tenancy;

public sealed class HttpInventoryActorContext(IHttpContextAccessor httpContextAccessor)
    : IInventoryActorContext
{
    public ActorIdentity? Actor
    {
        get
        {
            var user = httpContextAccessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var actorKindClaims = user.FindAll("actor_kind").ToArray();
            if (actorKindClaims.Length != 1)
            {
                return null;
            }

            var actorKind = actorKindClaims[0].Value switch
            {
                "user" => ActorKind.User,
                "service" => ActorKind.Service,
                "system" => ActorKind.System,
                _ => (ActorKind?)null
            };

            if (actorKind is null)
            {
                return null;
            }

            var subjectClaims = user.FindAll(ClaimTypes.NameIdentifier).ToArray();
            if (subjectClaims.Length != 1)
            {
                return null;
            }

            var subject = subjectClaims[0].Value;
            if (string.IsNullOrWhiteSpace(subject))
            {
                return null;
            }

            return new ActorIdentity(actorKind.Value, subject);
        }
    }
}
