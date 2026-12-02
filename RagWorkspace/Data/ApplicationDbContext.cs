using Microsoft.EntityFrameworkCore;
using RagWorkspace.Models;

namespace RagWorkspace.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();
    public DbSet<ChatSession> ChatSessions => Set<ChatSession>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<MessageCitation> MessageCitations => Set<MessageCitation>();
    public DbSet<WorkspaceMember> WorkspaceMembers => Set<WorkspaceMember>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(user => user.Id);
            entity.HasIndex(user => user.Email).IsUnique();
            entity.Property(user => user.UserName).HasMaxLength(200).IsRequired();
            entity.Property(user => user.Email).HasMaxLength(320).IsRequired();
            entity.Property(user => user.PasswordHash).HasMaxLength(500).IsRequired();
        });

        modelBuilder.Entity<WorkspaceMember>(entity =>
        {
            entity.HasKey(member => member.Id);
            entity.Property(member => member.Role).HasMaxLength(30).IsRequired();
            entity.HasIndex(member => new { member.ProjectId, member.UserId }).IsUnique();
            entity.HasOne(member => member.Project).WithMany(project => project.Members).HasForeignKey(member => member.ProjectId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(member => member.User).WithMany().HasForeignKey(member => member.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.HasKey(log => log.Id);
            entity.Property(log => log.UserEmail).HasMaxLength(320).IsRequired();
            entity.Property(log => log.Action).HasMaxLength(100).IsRequired();
            entity.HasIndex(log => new { log.ProjectId, log.CreatedAtUtc });
            entity.HasOne(log => log.Project).WithMany(project => project.AuditLogs).HasForeignKey(log => log.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Project>(entity =>
        {
            entity.HasKey(project => project.Id);
            entity.Property(project => project.Name).HasMaxLength(200).IsRequired();
            entity.HasOne(project => project.User)
                .WithMany(user => user.Projects)
                .HasForeignKey(project => project.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Document>(entity =>
        {
            entity.HasKey(document => document.Id);
            entity.Property(document => document.FileName).HasMaxLength(500).IsRequired();
            entity.Property(document => document.StoragePath).HasMaxLength(1000).IsRequired();
            entity.Property(document => document.FileSizeBytes).IsRequired();
            entity.Property(document => document.ContentType).HasMaxLength(200);
            entity.HasOne(document => document.Project)
                .WithMany(project => project.Documents)
                .HasForeignKey(document => document.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentChunk>(entity =>
        {
            entity.HasKey(chunk => chunk.Id);
            entity.Property(chunk => chunk.Content).IsRequired();
            entity.HasIndex(chunk => new { chunk.DocumentId, chunk.ChunkIndex }).IsUnique();
            entity.HasIndex(chunk => new { chunk.DocumentId, chunk.PageNumber });
            entity.HasOne(chunk => chunk.Document)
                .WithMany(document => document.Chunks)
                .HasForeignKey(chunk => chunk.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChatSession>(entity =>
        {
            entity.HasKey(session => session.Id);
            entity.Property(session => session.Title).HasMaxLength(200);
            entity.HasOne(session => session.User)
                .WithMany(user => user.ChatSessions)
                .HasForeignKey(session => session.UserId)
                .OnDelete(DeleteBehavior.NoAction);
            entity.HasOne(session => session.Project)
                .WithMany(project => project.ChatSessions)
                .HasForeignKey(session => session.ProjectId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ChatMessage>(entity =>
        {
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Role).HasMaxLength(50).IsRequired();
            entity.Property(message => message.Content).IsRequired();
            entity.HasOne(message => message.ChatSession)
                .WithMany(session => session.Messages)
                .HasForeignKey(message => message.ChatSessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MessageCitation>(entity =>
        {
            entity.HasKey(citation => citation.Id);
            entity.HasOne(citation => citation.ChatMessage)
                .WithMany(message => message.Citations)
                .HasForeignKey(citation => citation.ChatMessageId)
                .OnDelete(DeleteBehavior.NoAction);
            entity.HasOne(citation => citation.DocumentChunk)
                .WithMany(chunk => chunk.MessageCitations)
                .HasForeignKey(citation => citation.DocumentChunkId)
                .OnDelete(DeleteBehavior.NoAction);
        });
    }
}
