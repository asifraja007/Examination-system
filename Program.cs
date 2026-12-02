using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options => options.LoginPath = "/login");
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery();

var app = builder.Build();
var store = new Store(Path.GetFullPath(app.Configuration["ExamDataPath"] ??
    Path.Combine(app.Environment.ContentRootPath, "App_Data", "exams.json")));
var hasher = new PasswordHasher<string>();
var adminPassword = app.Configuration["ExamAdminPassword"];
var adminHash = string.IsNullOrWhiteSpace(adminPassword) ? null : hasher.HashPassword("admin", adminPassword);

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method) &&
        !await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context))
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsync("This form expired. Reload the page and try again.");
        return;
    }

    await next(context);
});

app.MapGet("/", (HttpContext context) =>
{
    if (context.User.IsInRole("Admin")) return Results.Redirect("/admin");
    if (context.User.IsInRole("Student")) return Results.Redirect("/exams");
    return Page(context, "Online Examination System", """
        <section class="hero"><h1>Online Examination System</h1>
        <p>Take timed multiple-choice exams and see your score as soon as you submit.</p>
        <div class="actions"><a class="button" href="/login">Sign in</a>
        <a class="button secondary" href="/register">Create student account</a></div></section>
        """);
});

app.MapGet("/login", (HttpContext context) => AccountForm(context, "Sign in", "/login"));
app.MapGet("/register", (HttpContext context) => AccountForm(context, "Create student account", "/register"));

app.MapPost("/register", async (HttpContext context) =>
{
    var form = await context.Request.ReadFormAsync();
    var name = form["username"].ToString().Trim().ToLowerInvariant();
    var password = form["password"].ToString();
    if (name.Length is < 3 or > 30 || name == "admin" ||
        !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ||
        password.Length is < 8 or > 128)
        return AccountForm(context, "Create student account", "/register",
            "Choose a username with 3–30 letters, digits, underscores or hyphens and a password with 8–128 characters.");

    var account = new Account(name, hasher.HashPassword(name, password));
    var added = store.Write(data =>
    {
        if (data.Students.Any(student => student.Name == name)) return false;
        data.Students.Add(account);
        return true;
    });
    return added ? Results.Redirect("/login") :
        AccountForm(context, "Create student account", "/register", "That username is already in use.");
});

app.MapPost("/login", async (HttpContext context) =>
{
    var form = await context.Request.ReadFormAsync();
    var name = form["username"].ToString().Trim().ToLowerInvariant();
    var password = form["password"].ToString();
    var isAdmin = name == "admin";
    var hash = isAdmin ? adminHash : store.Read(data =>
        data.Students.FirstOrDefault(student => student.Name == name)?.PasswordHash);
    if (password.Length > 128 || hash is null ||
        hasher.VerifyHashedPassword(name, hash, password) == PasswordVerificationResult.Failed)
        return AccountForm(context, "Sign in", "/login", "Invalid username or password.");

    var identity = new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, name), new Claim(ClaimTypes.Role, isAdmin ? "Admin" : "Student")],
        CookieAuthenticationDefaults.AuthenticationScheme);
    await context.SignInAsync(new ClaimsPrincipal(identity));
    return Results.Redirect(isAdmin ? "/admin" : "/exams");
});

app.MapPost("/logout", async (HttpContext context) =>
{
    await context.SignOutAsync();
    return Results.Redirect("/");
}).RequireAuthorization();

var admin = app.MapGroup("/admin").RequireAuthorization(policy => policy.RequireRole("Admin"));
admin.MapGet("", (HttpContext context) =>
{
    var exams = store.Read(data => string.Concat(data.Exams.Select(exam => $"""
        <li><a href="/admin/{exam.Id}">{H(exam.Title)}</a>
        <span class="muted">{(exam.Published ? "Published" : "Draft")} · {exam.Questions.Count} questions</span></li>
        """)));
    return Page(context, "Exam management", $"""
        <h1>Exam management</h1>
        <section class="panel"><h2>Create an exam</h2>
        {Form(context, "/admin", """
            <label>Exam title<input name="title" required maxlength="100"></label>
            <label>Duration in minutes<input type="number" name="minutes" min="1" max="180" value="15" required></label>
            <button>Create draft</button>
            """)}</section>
        <section class="panel"><h2>Your exams</h2>{List(exams, "No exams yet.")}</section>
        """);
});

admin.MapPost("", async (HttpContext context) =>
{
    var form = await context.Request.ReadFormAsync();
    var title = form["title"].ToString().Trim();
    if (title.Length is < 1 or > 100 || !int.TryParse(form["minutes"], out var minutes) ||
        minutes is < 1 or > 180) return Error(context, "Enter a title and a duration of 1–180 minutes.", "/admin");

    var exam = new Exam(Guid.NewGuid(), title, minutes, []);
    store.Write(data => { data.Exams.Add(exam); return exam.Id; });
    return Results.Redirect($"/admin/{exam.Id}");
});

admin.MapGet("/{id:guid}", (HttpContext context, Guid id) => store.Read(data =>
{
    var exam = data.Exams.Find(item => item.Id == id);
    if (exam is null) return Results.NotFound();
    var questions = string.Concat(exam.Questions.Select(question =>
        $"<li>{H(question.Prompt)} <span class=\"muted\">Correct answer: {H(question.Options[question.Correct])}</span></li>"));
    var scores = string.Concat(data.Attempts.Where(attempt => attempt.ExamId == id).Select(attempt =>
        $"<li>{H(attempt.Student)}<span>{(attempt.Score is int score ? $"{score}/{exam.Questions.Count}" : attempt.Deadline <= DateTimeOffset.UtcNow ? "Expired" : "In progress")}</span></li>"));

    var editor = exam.Published ? "" : $"""
        <section class="panel"><h2>Add a question</h2>
        {Form(context, $"/admin/{id}/questions", """
            <label>Question<input name="prompt" maxlength="300" required></label>
            <div class="options">
            <label>Option A<input name="a" maxlength="160" required></label>
            <label>Option B<input name="b" maxlength="160" required></label>
            <label>Option C<input name="c" maxlength="160" required></label>
            <label>Option D<input name="d" maxlength="160" required></label>
            </div>
            <label>Correct answer<select name="correct"><option value="0">A</option><option value="1">B</option><option value="2">C</option><option value="3">D</option></select></label>
            <button>Add question</button>
            """)}</section>
        """;
    var publish = !exam.Published && exam.Questions.Count > 0
        ? Form(context, $"/admin/{id}/publish", "<button>Publish exam</button>") : "";
    return Page(context, exam.Title, $"""
        <a href="/admin">← Exam management</a>
        <h1>{H(exam.Title)}</h1><p>{exam.Minutes} minutes · {(exam.Published ? "Published" : "Draft")}</p>
        <section class="panel"><h2>Questions</h2>{List(questions, "Add a question to publish this exam.")}{publish}</section>
        {editor}
        <section class="panel"><h2>Student attempts</h2>{List(scores, "No attempts yet.")}</section>
        """);
}));

admin.MapPost("/{id:guid}/questions", async (HttpContext context, Guid id) =>
{
    var form = await context.Request.ReadFormAsync();
    var prompt = form["prompt"].ToString().Trim();
    var options = new[] { "a", "b", "c", "d" }.Select(key => form[key].ToString().Trim()).ToArray();
    if (prompt.Length is < 1 or > 300 || options.Any(option => option.Length is < 1 or > 160) ||
        options.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 4 ||
        !int.TryParse(form["correct"], out var correct) || correct is < 0 or > 3)
        return Error(context, "Enter a question, four distinct options and a correct answer.", $"/admin/{id}");

    var added = store.Write(data =>
    {
        var exam = data.Exams.Find(item => item.Id == id);
        if (exam is null || exam.Published || exam.Questions.Count >= 100) return false;
        exam.Questions.Add(new Question(prompt, options, correct));
        return true;
    });
    return added ? Results.Redirect($"/admin/{id}") : Error(context, "Only drafts with fewer than 100 questions accept new questions.", $"/admin/{id}");
});

admin.MapPost("/{id:guid}/publish", (HttpContext context, Guid id) =>
{
    var published = store.Write(data =>
    {
        var exam = data.Exams.Find(item => item.Id == id);
        if (exam is null || exam.Questions.Count == 0) return false;
        exam.Published = true;
        return true;
    });
    return published ? Results.Redirect($"/admin/{id}") : Error(context, "Add a question before publishing.", "/admin");
});

var students = app.MapGroup("/exams").RequireAuthorization(policy => policy.RequireRole("Student"));
students.MapGet("", (HttpContext context) => store.Read(data =>
{
    var name = context.User.Identity!.Name!;
    var cards = string.Concat(data.Exams.Where(exam => exam.Published).Select(exam =>
    {
        var attempt = data.Attempts.Find(item => item.ExamId == exam.Id && item.Student == name);
        var action = attempt is null
            ? Form(context, $"/exams/{exam.Id}/start", "<button>Start exam</button>")
            : $"""<a class="button secondary" href="/exams/attempts/{attempt.Id}">{(attempt.Score.HasValue || attempt.Deadline <= DateTimeOffset.UtcNow ? "View result" : "Resume exam")}</a>""";
        return $"""
            <article class="panel"><h2>{H(exam.Title)}</h2>
            <p class="muted">{exam.Questions.Count} questions · {exam.Minutes} minutes</p>{action}</article>
            """;
    }));
    return Page(context, "Student dashboard", $"""
        <h1>Available exams</h1><p class="muted">Signed in as {H(name)}</p>
        {(cards.Length == 0 ? "<p>No exams have been published yet.</p>" : cards)}
        """);
}));

students.MapPost("/{id:guid}/start", (HttpContext context, Guid id) =>
{
    var name = context.User.Identity!.Name!;
    var attemptId = store.Write<Guid?>(data =>
    {
        var exam = data.Exams.Find(item => item.Id == id && item.Published);
        if (exam is null) return null;
        var attempt = data.Attempts.Find(item => item.ExamId == id && item.Student == name);
        if (attempt is not null) return attempt.Id;
        attempt = new Attempt(Guid.NewGuid(), id, name, DateTimeOffset.UtcNow.AddMinutes(exam.Minutes));
        data.Attempts.Add(attempt);
        return attempt.Id;
    });
    return attemptId is Guid key ? Results.Redirect($"/exams/attempts/{key}") : Results.NotFound();
});

students.MapGet("/attempts/{id:guid}", (HttpContext context, Guid id) => store.Read(data =>
{
    var attempt = data.Attempts.Find(item => item.Id == id && item.Student == context.User.Identity!.Name);
    if (attempt is null) return Results.NotFound();
    var exam = data.Exams.First(item => item.Id == attempt.ExamId);
    if (attempt.Score is int score)
        return Page(context, "Exam result", $"""
            <section class="panel"><h1>{H(exam.Title)}</h1><p class="score">{score} / {exam.Questions.Count}</p>
            <p>{(100.0 * score / exam.Questions.Count):0.#}% correct</p>
            <a href="/exams">Back to exams</a></section>
            """);
    var remaining = attempt.Deadline - DateTimeOffset.UtcNow;
    if (remaining <= TimeSpan.Zero)
        return Error(context, "Time expired before this attempt was submitted.", "/exams");

    var seconds = (int)Math.Ceiling(remaining.TotalSeconds);
    var questions = string.Concat(exam.Questions.Select((question, i) =>
    {
        var options = string.Concat(question.Options.Select((option, index) =>
            $"""<label class="choice"><input type="radio" name="q{i}" value="{index}"> {H(option)}</label>"""));
        return $"""<fieldset class="panel"><legend>{i + 1}. {H(question.Prompt)}</legend>{options}</fieldset>""";
    }));
    return Page(context, exam.Title, $"""
        <h1>{H(exam.Title)}</h1>
        <p id="timer" data-ms="{(long)remaining.TotalMilliseconds}" aria-live="off">Time remaining: {seconds / 60}:{seconds % 60:00}</p>
        <p class="muted">Submit before time expires. One attempt per exam.</p>
        {Form(context, $"/exams/attempts/{id}", questions + "<button>Submit exam</button>")}
        <script src="/timer.js" defer></script>
        """);
}));

students.MapPost("/attempts/{id:guid}", async (HttpContext context, Guid id) =>
{
    var receivedAt = DateTimeOffset.UtcNow;
    var form = await context.Request.ReadFormAsync();
    var found = store.Write(data =>
    {
        var attempt = data.Attempts.Find(item => item.Id == id && item.Student == context.User.Identity!.Name);
        if (attempt is null) return false;
        if (attempt.Score.HasValue || receivedAt >= attempt.Deadline) return true;

        var exam = data.Exams.First(item => item.Id == attempt.ExamId);
        attempt.Score = exam.Questions.Where((question, i) =>
            int.TryParse(form[$"q{i}"], out var answer) && answer == question.Correct).Count();
        return true;
    });
    return found ? Results.Redirect($"/exams/attempts/{id}") : Results.NotFound();
});

app.Run();

static string H(string value) => WebUtility.HtmlEncode(value);

static string List(string items, string empty) =>
    items.Length == 0 ? $"<p class=\"muted\">{H(empty)}</p>" : $"<ul class=\"rows\">{items}</ul>";

static string Form(HttpContext context, string action, string content)
{
    var tokens = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
    return $"""
        <form action="{H(action)}" method="post">
          <input type="hidden" name="{H(tokens.FormFieldName)}" value="{H(tokens.RequestToken!)}">
          {content}
        </form>
        """;
}

static IResult AccountForm(HttpContext context, string title, string action, string? message = null) =>
    Page(context, title, $"""
        <section class="panel account"><h1>{H(title)}</h1>
        {(message is null ? "" : $"<p class=\"error\" role=\"alert\">{H(message)}</p>")}
        {Form(context, action, $"""
            <label>Username<input name="username" autocomplete="username" maxlength="30" required></label>
            <label>Password<input name="password" type="password" autocomplete="{(action == "/login" ? "current-password" : "new-password")}" maxlength="128" required></label>
            <button>{H(title)}</button>
            """)}
        {(action == "/login" ? """<p><a href="/register">Create a student account</a></p>""" : """<p><a href="/login">Already have an account? Sign in</a></p>""")}
        </section>
        """);

static IResult Error(HttpContext context, string message, string back) =>
    Page(context, "Exam status", $"""
        <section class="panel"><h1>Exam status</h1><p>{H(message)}</p><a href="{H(back)}">Go back</a></section>
        """);

static IResult Page(HttpContext context, string title, string content)
{
    context.Response.Headers.CacheControl = "no-store";
    var logout = context.User.Identity?.IsAuthenticated == true
        ? Form(context, "/logout", """<button class="secondary">Sign out</button>""") : "";
    return Results.Content($"""
        <!doctype html>
        <html lang="en">
          <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
          <title>{H(title)} · Exam Portal</title><link rel="stylesheet" href="/site.css"></head>
          <body><header><nav><a class="brand" href="/">Exam Portal</a>{logout}</nav></header>
          <main>{content}</main></body>
        </html>
        """, "text/html; charset=utf-8");
}
