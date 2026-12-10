using Microsoft.AspNetCore.Identity;

namespace Expify.Api.Data;

// The account entity. No extra fields yet; later slices hang owner-scoped data off its Id.
public class AppUser : IdentityUser
{
}
