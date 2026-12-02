# Online Examination System

A college mini project built with ASP.NET Core on .NET 8. It uses server-rendered pages and stores accounts, exams and scores in a local JSON file. The project has no external NuGet dependencies.

## Run locally

Install the .NET 8 SDK, open a terminal in this folder, and run:

```bash
read -rsp 'Choose an admin password: ' ExamAdminPassword
echo
export ExamAdminPassword
dotnet run -- --urls http://localhost:5000
```

Open http://localhost:5000. Sign in with username `admin` and the password you chose (up to 128 characters). If the admin password is unset, admin sign-in is disabled.

## Try the complete flow

1. As admin, create an exam, add multiple-choice questions, and publish it.
2. Sign out or use a private browser window. Register a student account.
3. Sign in as the student, start the exam, and submit before the timer expires.
4. Check the score immediately. Sign in as admin to view all attempts for that exam.

Students get one attempt per exam. Unanswered questions count as incorrect. The timer keeps running if a student leaves the page. Answers are recorded on submission, so submit before leaving or before time expires. Published questions stay fixed for consistent grading.

Data lives in `App_Data/exams.json` by default. Set `ExamDataPath` to change the location. Run one app instance per data file. The project is configured for local demonstration.
