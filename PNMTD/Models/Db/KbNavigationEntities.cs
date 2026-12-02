using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PNMTD.Models.Db;

[Audited, Table("kb_navigation_settings")]
public class KbNavigationSettingsEntity
{
    public int Id { get; set; }
    public bool FoldersEnabled { get; set; }
    public bool BooksEnabled { get; set; }
}

[Audited, Table("kb_books")]
public class KbBookEntity
{
    public static readonly Guid DefaultId = new("8faefef6-34a7-4125-91ad-8a690a46fdba");
    public Guid Id { get; set; }
    [MaxLength(120)] public string Name { get; set; } = "";
}

[Audited, Table("kb_folders")]
public class KbFolderEntity
{
    public static readonly Guid DefaultId = new("5db9eb9d-d098-49e9-9291-dbd5224fcd3c");
    public Guid Id { get; set; }
    public Guid BookId { get; set; }
    public Guid? ParentId { get; set; }
    [MaxLength(120)] public string Name { get; set; } = "";
    [MaxLength(7)] public string? Color { get; set; }
    public bool IsDefault { get; set; }
}
