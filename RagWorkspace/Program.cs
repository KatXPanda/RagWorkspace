using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using RagWorkspace.Data;
using RagWorkspace.Configuration;
using RagWorkspace.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using RagWorkspace.Models;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/Denied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"), sqlOptions =>
        sqlOptions.CommandTimeout(120))
        .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning)));

var aiOptions = new AiOptions();
builder.Configuration.GetSection(AiOptions.SectionName).Bind(aiOptions);
aiOptions.ApiKey = aiOptions.ApiKey.Trim();
builder.Services.Configure<AiOptions>(builder.Configuration.GetSection(AiOptions.SectionName));
builder.Services.AddConfiguredAiServices(aiOptions);

builder.Services.AddScoped<DocumentIngestionService>();
builder.Services.AddScoped<RagChatService>();
builder.Services.AddScoped<DocumentManagementService>();
builder.Services.AddScoped<WorkspaceManagementService>();
builder.Services.AddScoped<ChatSessionService>();
builder.Services.AddScoped<WorkspaceAccessService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var database = dbContext.Database;
    await database.MigrateAsync();
    await database.ExecuteSqlRawAsync("""
        IF COL_LENGTH('Users', 'PasswordHash') IS NULL
            ALTER TABLE [Users] ADD [PasswordHash] nvarchar(500) NOT NULL CONSTRAINT [DF_Users_PasswordHash] DEFAULT N'';
        IF COL_LENGTH('Users', 'IsActive') IS NULL
            ALTER TABLE [Users] ADD [IsActive] bit NOT NULL CONSTRAINT [DF_Users_IsActive] DEFAULT 1;
        IF COL_LENGTH('Users', 'IsAdmin') IS NULL
            ALTER TABLE [Users] ADD [IsAdmin] bit NOT NULL CONSTRAINT [DF_Users_IsAdmin] DEFAULT 0;
        """);
    await database.ExecuteSqlRawAsync("""
        IF OBJECT_ID(N'[WorkspaceMembers]', N'U') IS NULL
        BEGIN
            CREATE TABLE [WorkspaceMembers] (
                [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_WorkspaceMembers] PRIMARY KEY,
                [ProjectId] uniqueidentifier NOT NULL,
                [UserId] uniqueidentifier NOT NULL,
                [Role] nvarchar(30) NOT NULL,
                [AddedAtUtc] datetime2 NOT NULL,
                CONSTRAINT [FK_WorkspaceMembers_Projects_ProjectId] FOREIGN KEY ([ProjectId]) REFERENCES [Projects]([Id]) ON DELETE CASCADE,
                CONSTRAINT [FK_WorkspaceMembers_Users_UserId] FOREIGN KEY ([UserId]) REFERENCES [Users]([Id])
            );
            CREATE UNIQUE INDEX [IX_WorkspaceMembers_ProjectId_UserId] ON [WorkspaceMembers]([ProjectId], [UserId]);
            CREATE INDEX [IX_WorkspaceMembers_UserId] ON [WorkspaceMembers]([UserId]);
        END;
        IF OBJECT_ID(N'[AuditLogs]', N'U') IS NULL
        BEGIN
            CREATE TABLE [AuditLogs] (
                [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_AuditLogs] PRIMARY KEY,
                [ProjectId] uniqueidentifier NOT NULL,
                [UserEmail] nvarchar(320) NOT NULL,
                [Action] nvarchar(100) NOT NULL,
                [Details] nvarchar(max) NULL,
                [CreatedAtUtc] datetime2 NOT NULL,
                CONSTRAINT [FK_AuditLogs_Projects_ProjectId] FOREIGN KEY ([ProjectId]) REFERENCES [Projects]([Id]) ON DELETE CASCADE
            );
            CREATE INDEX [IX_AuditLogs_ProjectId_CreatedAtUtc] ON [AuditLogs]([ProjectId], [CreatedAtUtc]);
        END;
        """);

    var developmentAccounts = new[]
    {
        new { Email = "default@ragworkspace.local", Password = "default@123" },
        new { Email = "local@example.com", Password = "local@123" }
    };

    foreach (var account in developmentAccounts)
    {
        var user = await dbContext.Users.SingleOrDefaultAsync(item => item.Email == account.Email);
        if (user is null)
        {
            dbContext.Users.Add(new User
            {
                Id = Guid.NewGuid(),
                UserName = account.Email,
                Email = account.Email,
                PasswordHash = account.Password,
                IsActive = true
            });
        }
        else
        {
            user.UserName = account.Email;
            user.PasswordHash = account.Password;
            user.IsActive = true;
        }
    }

    await dbContext.SaveChangesAsync();
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllers();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();
