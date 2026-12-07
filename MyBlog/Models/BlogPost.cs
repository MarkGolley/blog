namespace MyBlog.Models;

public class BlogPost
{
    public string Id { get; set; } = string.Empty;  // slug
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string CoverImageUrl { get; set; } = string.Empty;
    public string CardImageUrl { get; set; } = string.Empty;
    public DateTime DatePosted { get; set; }
    public List<string> Tags { get; set; } = new();
    public int ReadingTimeMinutes { get; set; }
}
