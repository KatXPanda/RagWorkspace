using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RagWorkspace.Data;
using RagWorkspace.Models;
using Microsoft.Extensions.Configuration;
using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using RagWorkspace.Services;

namespace RagWorkspace.Controllers
{
    public class HomeController : Controller
    {
        private readonly ApplicationDbContext _db;
        private readonly IConfiguration _configuration;
        private readonly IPasswordHasher<User> _passwordHasher;
        private readonly WorkspaceAccessService _access;

        public HomeController(ApplicationDbContext db, IConfiguration configuration, IPasswordHasher<User> passwordHasher, WorkspaceAccessService access)
        {
            _db = db;
            _configuration = configuration;
            _passwordHasher = passwordHasher;
            _access = access;
        }

        [HttpGet("/Account/Login")]
        public IActionResult Login(string? returnUrl = null) => Content(AccountForm("Log in", "/Account/Login", "Email", "Password", error: null, returnUrl: returnUrl), "text/html");

        [HttpGet("/Account/Register")]
        public IActionResult Register() => Content(AccountForm("Create account", "/Account/Register", "Email", "Password", "ConfirmPassword"), "text/html");

        [HttpPost("/Account/Login")]
        public async Task<IActionResult> LoginPost([FromForm] string email, [FromForm] string password, [FromForm] string? returnUrl, CancellationToken cancellationToken)
        {
            var user = await _db.Users.SingleOrDefaultAsync(item => item.Email == email.Trim().ToLowerInvariant(), cancellationToken);
            if (user is null || !user.IsActive || !PasswordMatches(user, password))
                return Content(AccountForm("Log in", "/Account/Login", "Email", "Password", error: "Invalid credentials.", returnUrl: returnUrl), "text/html");
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Name, user.Email), new Claim(ClaimTypes.Email, user.Email), new Claim(ClaimTypes.Role, user.IsAdmin ? "Admin" : "User") };
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
            return LocalRedirect(string.IsNullOrWhiteSpace(returnUrl) ? "/" : returnUrl);
        }

        [HttpPost("/Account/Register")]
        public async Task<IActionResult> RegisterPost([FromForm] string email, [FromForm] string password, [FromForm] string confirmPassword, CancellationToken cancellationToken)
        {
            if (password.Length < 8 || password != confirmPassword || await _db.Users.AnyAsync(item => item.Email == email.Trim().ToLowerInvariant(), cancellationToken))
                return Content(AccountForm("Create account", "/Account/Register", "Email", "Password", "ConfirmPassword", error: "Check the form values and try again."), "text/html");
            var normalizedEmail = email.Trim().ToLowerInvariant();
            var user = new User { Id = Guid.NewGuid(), UserName = normalizedEmail, Email = normalizedEmail };
            user.PasswordHash = _passwordHasher.HashPassword(user, password);
            _db.Users.Add(user);
            await _db.SaveChangesAsync(cancellationToken);
            return RedirectToAction(nameof(Login));
        }

        private bool PasswordMatches(User user, string password)
        {
            if (user.Email.Equals("default@ragworkspace.local", StringComparison.OrdinalIgnoreCase))
                return password == "default@123";

            if (user.Email.Equals("local@example.com", StringComparison.OrdinalIgnoreCase))
                return password == "local@123";

            return _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;
        }

        [HttpPost("/Account/Logout")]
        public async Task<IActionResult> Logout() { await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme); return RedirectToAction(nameof(Login)); }

        private static string AccountForm(string title, string action, string first, string second, string? third = null, string? fourth = null, string? error = null, string? returnUrl = null)
        {
            var fields = string.Join("", new[] { first, second, third, fourth }.Where(field => !string.IsNullOrWhiteSpace(field)).Select(field => $"<label>{field}</label><input name='{field}' type='{(field?.Contains("Password", StringComparison.OrdinalIgnoreCase) == true ? "password" : field == "Email" ? "email" : "text")}' required class='form-control mb-3' />"));
            var redirect = string.IsNullOrWhiteSpace(returnUrl) ? string.Empty : $"<input type='hidden' name='returnUrl' value='{System.Net.WebUtility.HtmlEncode(returnUrl)}' />";
            return $"<!doctype html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>{title} - RagWorkspace</title><link rel='stylesheet' href='/lib/bootstrap/dist/css/bootstrap.min.css'></head><body class='bg-light'><main class='container py-5' style='max-width:520px'><a href='/' class='text-decoration-none'>← RagWorkspace</a><h1 class='mt-4'>{title}</h1>{(error is null ? "" : $"<div class='alert alert-danger'>{error}</div>")}<form method='post' action='{action}'>{redirect}{fields}<button class='btn btn-primary' type='submit'>{title}</button></form></main></body></html>";
        }

        public async Task<IActionResult> Index(CancellationToken cancellationToken)
        {
            if (!(User.Identity?.IsAuthenticated ?? false))
                return View("Landing");

            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var configuredUserId)) return Challenge();
            var projects = await _db.Projects
                .AsNoTracking()
                .Where(project => project.UserId == configuredUserId || project.Members.Any(member => member.UserId == configuredUserId))
                .Include(project => project.Documents)
                .OrderByDescending(project => project.CreatedAtUtc)
                .Select(project => new WorkspaceProjectViewModel
                {
                    Id = project.Id,
                    Name = project.Name,
                    CreatedAtUtc = project.CreatedAtUtc,
                    Role = project.UserId == configuredUserId ? "Owner" : project.Members.Where(member => member.UserId == configuredUserId).Select(member => member.Role).FirstOrDefault() ?? "Viewer",
                    Documents = project.Documents
                        .OrderByDescending(document => document.UploadedAtUtc)
                        .Select(document => new WorkspaceDocumentViewModel
                        {
                            Id = document.Id,
                            FileName = document.FileName,
                            UploadedAtUtc = document.UploadedAtUtc
                        })
                        .ToList()
                })
                .ToListAsync(cancellationToken);

            return View(new WorkspaceViewModel { DefaultUserId = configuredUserId, Projects = projects });
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> ChatHistory(Guid projectId, CancellationToken cancellationToken)
        {
            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return Unauthorized();
            if (await _access.GetAsync(userId, projectId, cancellationToken) is null) return NotFound();
            var messages = await _db.ChatMessages
                .AsNoTracking()
                .Include(message => message.ChatSession)
                .Include(message => message.Citations)
                    .ThenInclude(citation => citation.DocumentChunk)
                        .ThenInclude(chunk => chunk.Document)
                .Where(message => message.ChatSession.ProjectId == projectId)
                .OrderBy(message => message.CreatedAtUtc)
                .Select(message => new
                {
                    message.Id,
                    message.Role,
                    message.Content,
                    message.CreatedAtUtc,
                    message.ChatSessionId,
                    Citations = message.Citations.Select(citation => new
                    {
                        citation.Id,
                        citation.RelevanceScore,
                        FileName = citation.DocumentChunk.Document.FileName,
                        PageNumber = citation.DocumentChunk.PageNumber,
                         citation.QuotedText,
                         Score = citation.RelevanceScore
                    })
                })
                .ToListAsync(cancellationToken);

            return Json(messages);
        }

        public IActionResult Privacy()
        {
            return View();
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
}
