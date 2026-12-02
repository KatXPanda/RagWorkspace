using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RagWorkspace.Data;

namespace RagWorkspace.Controllers;

[Authorize(Roles = "Admin")]
public sealed class AdminController(ApplicationDbContext db) : Controller
{
    public async Task<IActionResult> Index(CancellationToken cancellationToken) => View(await db.Users.Include(user => user.Projects).OrderBy(user => user.Email).ToListAsync(cancellationToken));

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetStatus(Guid id, bool active, CancellationToken cancellationToken)
    {
        var user = await db.Users.FindAsync([id], cancellationToken);
        if (user is null) return NotFound();
        user.IsActive = active;
        await db.SaveChangesAsync(cancellationToken);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetAdmin(Guid id, bool admin, CancellationToken cancellationToken)
    {
        var user = await db.Users.FindAsync([id], cancellationToken);
        if (user is null) return NotFound();
        user.IsAdmin = admin;
        await db.SaveChangesAsync(cancellationToken);
        return RedirectToAction(nameof(Index));
    }
}
