using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace StudyJit.Api.Data;

public class ApiDbContext(DbContextOptions<ApiDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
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

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<AppUser>(e =>
        {
            e.Property(u => u.Name).HasMaxLength(255);
            e.Property(u => u.AdminRole).HasMaxLength(20);
        });

        b.Entity<RefreshToken>(e =>
        {
            e.Property(t => t.TokenHash).HasMaxLength(64);
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => t.FamilyId);
            e.HasIndex(t => t.UserId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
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
    }
}
