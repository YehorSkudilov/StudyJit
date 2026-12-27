using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StudyJit.Api.Admin;
using StudyJit.Api.Ads;
using StudyJit.Api.Bugs;
using StudyJit.Api.Subscriptions;

namespace StudyJit.Api.Data;

public class ApiDbContext(DbContextOptions<ApiDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    /// <summary>When each account was last used, and which are deactivated for not being used (Auth/AccountActivity.cs).</summary>
    public DbSet<AccountUse> AccountUses => Set<AccountUse>();
    public DbSet<Folder> Folders => Set<Folder>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<StoredFile> Files => Set<StoredFile>();
    public DbSet<Quiz> Quizzes => Set<Quiz>();
    public DbSet<QuizQuestion> QuizQuestions => Set<QuizQuestion>();
    public DbSet<QuizTerm> QuizTerms => Set<QuizTerm>();
    public DbSet<QuizStatement> QuizStatements => Set<QuizStatement>();
    public DbSet<QuizShortAnswer> QuizShortAnswers => Set<QuizShortAnswer>();
    public DbSet<QuizWrittenAnswer> QuizWrittenAnswers => Set<QuizWrittenAnswer>();
    public DbSet<QuizFile> QuizFiles => Set<QuizFile>();
    public DbSet<ServerSetting> Settings => Set<ServerSetting>();
    public DbSet<StudyAnswer> StudyAnswers => Set<StudyAnswer>();
    public DbSet<StudyBest> StudyBests => Set<StudyBest>();
    /// <summary>The web admin's roles and who has them (Admin/AdminRoles.cs).</summary>
    public DbSet<AdminRoleDefinition> AdminRoles => Set<AdminRoleDefinition>();
    public DbSet<AdminUserRole> AdminUserRoles => Set<AdminUserRole>();
    /// <summary>The web admin's Bugs: one report per distinct error, and each time one happened (Bugs/ErrorReports.cs).</summary>
    public DbSet<ErrorReport> ErrorReports => Set<ErrorReport>();
    public DbSet<ServerError> ServerErrors => Set<ServerError>();
    /// <summary>StudyJit Pro bought in the stores (Subscriptions/), and the free generations used without it.</summary>
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<GenerationUse> GenerationUses => Set<GenerationUse>();
    /// <summary>Rewarded ads watched for AI generations (Ads/AdRewards.cs).</summary>
    public DbSet<AdReward> AdRewards => Set<AdReward>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<AppUser>(e =>
        {
            e.Property(u => u.Name).HasMaxLength(255);
        });

        b.Entity<RefreshToken>(e =>
        {
            e.Property(t => t.TokenHash).HasMaxLength(64);
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => t.FamilyId);
            e.HasIndex(t => t.UserId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AccountUse>(e =>
        {
            e.ToTable("account_use");
            e.HasKey(u => u.UserId);
            e.HasOne<AppUser>().WithOne().HasForeignKey<AccountUse>(u => u.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        // Deleting an account deletes everything it owns. Folder contents are deleted by the API (see FoldersController),
        // so the folder keys on quizzes and files only clear as a fallback.
        b.Entity<Folder>(e =>
        {
            e.Property(f => f.Name).HasMaxLength(255);
            e.Property(f => f.Context).HasMaxLength(16);
            e.HasIndex(f => new { f.UserId, f.Context, f.ParentId });
            e.HasOne<AppUser>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Folder>().WithMany().HasForeignKey(f => f.ParentId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(f => f.CourseId);
            e.HasOne<Course>().WithMany().HasForeignKey(f => f.CourseId).OnDelete(DeleteBehavior.Cascade);
        });

        // Deleting a course deletes its study sets and files (see CoursesController); the keys only clear as a fallback.
        b.Entity<Course>(e =>
        {
            e.Property(c => c.Code).HasMaxLength(50);
            e.Property(c => c.Name).HasMaxLength(255);
            e.Property(c => c.Term).HasMaxLength(50);
            e.Property(c => c.Color).HasMaxLength(20);
            e.HasIndex(c => c.UserId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<StoredFile>(e =>
        {
            e.HasIndex(f => f.CourseId);
            e.HasOne<Course>().WithMany().HasForeignKey(f => f.CourseId).OnDelete(DeleteBehavior.SetNull);
            e.ToTable("StoredFiles");
            e.Property(f => f.Name).HasMaxLength(255);
            e.Property(f => f.MimeType).HasMaxLength(255);
            e.HasIndex(f => new { f.UserId, f.FolderId });
            e.HasOne<AppUser>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Folder>().WithMany().HasForeignKey(f => f.FolderId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Quiz>(e =>
        {
            e.Property(q => q.Name).HasMaxLength(255);
            e.Property(q => q.GenerationStatus).HasMaxLength(20);
            e.Property(q => q.Kind).HasMaxLength(10).HasDefaultValue(QuizKind.Set);
            e.Property(q => q.SourceQuizIds).HasDefaultValueSql("'{}'");
            e.Property(q => q.QueuedParts).HasDefaultValueSql("'{}'");
            e.Property(q => q.CheatSheetSize).HasMaxLength(10).HasDefaultValue(CheatSheetSize.Full);
            e.Property(q => q.CheatSheetOrder).HasMaxLength(10).HasDefaultValue(CheatSheetOrder.Forward);
            e.Property(q => q.CheatSheetSections).HasDefaultValueSql("'{}'");
            e.Property(q => q.LastScore).HasPrecision(5, 2);
            e.HasIndex(q => new { q.UserId, q.FolderId });
            e.HasIndex(q => q.GenerationStatus);
            e.HasIndex(q => q.CourseId);
            e.HasOne<Course>().WithMany().HasForeignKey(q => q.CourseId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<AppUser>().WithMany().HasForeignKey(q => q.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Folder>().WithMany().HasForeignKey(q => q.FolderId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(q => q.Questions).WithOne().HasForeignKey(q => q.QuizId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(q => q.Terms).WithOne().HasForeignKey(t => t.QuizId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(q => q.Statements).WithOne().HasForeignKey(s => s.QuizId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(q => q.ShortAnswers).WithOne().HasForeignKey(s => s.QuizId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(q => q.WrittenAnswers).WithOne().HasForeignKey(w => w.QuizId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<QuizFile>(e =>
        {
            e.HasIndex(l => new { l.QuizId, l.FileId }).IsUnique();
            e.HasOne<Quiz>().WithMany().HasForeignKey(l => l.QuizId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<StoredFile>().WithMany().HasForeignKey(l => l.FileId).OnDelete(DeleteBehavior.Cascade);
        });

        // Practice history and bests go with the account, and a study set's answers with the set.
        b.Entity<StudyAnswer>(e =>
        {
            e.Property(a => a.Key).HasMaxLength(20);
            e.HasIndex(a => new { a.UserId, a.QuizId });
            e.HasOne<AppUser>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Quiz>().WithMany().HasForeignKey(a => a.QuizId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<StudyBest>(e =>
        {
            e.HasKey(x => new { x.UserId, x.Key });
            e.Property(x => x.Key).HasMaxLength(40);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ServerSetting>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
        });

        b.Entity<AdminRoleDefinition>(e =>
        {
            e.ToTable("admin_roles");
            e.HasKey(r => r.Name);
            e.Property(r => r.Name).HasMaxLength(AdminRoleDefinition.NameLength);
            e.Property(r => r.Description).HasMaxLength(300);
        });

        // Who has which web admin roles (any number each). Gone with the account; a role with people can't be deleted.
        b.Entity<AdminUserRole>(e =>
        {
            e.ToTable("admin_user_roles");
            e.HasKey(r => new { r.UserId, r.RoleName });
            e.Property(r => r.RoleName).HasMaxLength(AdminRoleDefinition.NameLength);
            e.HasIndex(r => r.RoleName);
            e.HasOne<AppUser>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AdminRoleDefinition>().WithMany().HasForeignKey(r => r.RoleName).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ErrorReport>(e =>
        {
            e.ToTable("error_reports");
            e.Property(x => x.Fingerprint).HasMaxLength(64);
            e.HasIndex(x => x.Fingerprint).IsUnique();
            e.Property(x => x.Source).HasMaxLength(32);
            e.Property(x => x.Type).HasMaxLength(256);
            e.Property(x => x.Message).HasMaxLength(2048);
            e.Property(x => x.Where).HasMaxLength(512);
            e.Property(x => x.LatestVersion).HasMaxLength(64);
            e.Property(x => x.Note).HasMaxLength(2000);
            e.Property(x => x.UserIds).HasColumnType("jsonb");
            e.HasIndex(x => new { x.Status, x.LastSeen });
        });

        // Each time an error happened, under its report. Not tied to an account: it stays after the account goes.
        b.Entity<ServerError>(e =>
        {
            e.ToTable("server_errors");
            e.Property(x => x.Method).HasMaxLength(16);
            e.Property(x => x.Path).HasMaxLength(512);
            e.Property(x => x.UserId).HasMaxLength(450);
            e.Property(x => x.Type).HasMaxLength(256);
            e.Property(x => x.Message).HasMaxLength(2048);
            e.Property(x => x.TraceId).HasMaxLength(128);
            e.Property(x => x.Source).HasMaxLength(32);
            e.Property(x => x.AppVersion).HasMaxLength(64);
            e.Property(x => x.Device).HasMaxLength(256);
            e.HasIndex(x => x.At);
            e.HasIndex(x => x.ReportId);
        });

        // Gone with the account (the store subscription itself is cancelled in the store).
        b.Entity<Subscription>(e =>
        {
            e.ToTable("subscriptions");
            e.Property(s => s.Provider).HasMaxLength(16);
            e.Property(s => s.ProductId).HasMaxLength(128);
            e.Property(s => s.BasePlanId).HasMaxLength(128);
            e.Property(s => s.PurchaseToken).HasMaxLength(512);
            e.Property(s => s.LinkedPurchaseToken).HasMaxLength(512);
            e.Property(s => s.State).HasMaxLength(32);
            e.HasIndex(s => new { s.Provider, s.PurchaseToken }).IsUnique();
            e.HasIndex(s => s.UserId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<GenerationUse>(e =>
        {
            e.ToTable("generation_uses");
            e.HasIndex(g => new { g.UserId, g.At });
            e.HasOne<AppUser>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AdReward>(e =>
        {
            e.ToTable("ad_rewards");
            e.Property(r => r.TransactionId).HasMaxLength(128);
            e.HasIndex(r => r.TransactionId).IsUnique();
            e.HasIndex(r => new { r.UserId, r.GrantedAt });
            e.HasOne<AppUser>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

/// <summary>For dotnet ef (migrations): the model only, no real database.</summary>
public class ApiDbContextFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<ApiDbContext>
{
    public ApiDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ApiDbContext>().UseNpgsql("Host=localhost;Database=design_time").Options);
}
