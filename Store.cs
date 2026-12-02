using System.Text.Json;

sealed record Account(string Name, string PasswordHash);
sealed record Question(string Prompt, string[] Options, int Correct);
sealed record Exam(Guid Id, string Title, int Minutes, List<Question> Questions)
{
    public bool Published { get; set; }
}

sealed record Attempt(Guid Id, Guid ExamId, string Student, DateTimeOffset Deadline)
{
    public int? Score { get; set; }
}

sealed class ExamData
{
    public List<Account> Students { get; init; } = [];
    public List<Exam> Exams { get; init; } = [];
    public List<Attempt> Attempts { get; init; } = [];
}

sealed class Store(string path)
{
    private readonly object gate = new();
    private ExamData data = File.Exists(path)
        ? JsonSerializer.Deserialize<ExamData>(File.ReadAllText(path)) ?? throw new InvalidDataException(path)
        : new();

    public T Read<T>(Func<ExamData, T> read)
    {
        lock (gate) return read(data);
    }

    public T Write<T>(Func<ExamData, T> write)
    {
        lock (gate)
        {
            var next = JsonSerializer.Deserialize<ExamData>(JsonSerializer.Serialize(data))!;
            var result = write(next);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(next));
            File.Move(path + ".tmp", path, overwrite: true);
            data = next;
            return result;
        }
    }
}
