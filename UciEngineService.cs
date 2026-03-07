using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace ChessTrainer;

internal static class UciEngineService
{
    private const int MateScore = 900_000;
    private static readonly Regex ScoreCpRegex = new(@"score cp (-?\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ScoreMateRegex = new(@"score mate (-?\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool TryFindBestMove(Position position, int moveTimeMs, out ChessMove move, out int score)
    {
        move = default;
        score = 0;

        var engine = ResolveEngineCommand();
        if (string.IsNullOrWhiteSpace(engine))
            return false;

        Process? process = null;
        try
        {
            process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = engine,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            process.Start();

            using var input = process.StandardInput;
            using var output = process.StandardOutput;

            input.WriteLine("uci");
            if (!WaitForToken(output, "uciok", 2000)) return false;

            input.WriteLine("isready");
            if (!WaitForToken(output, "readyok", 2000)) return false;

            input.WriteLine("ucinewgame");
            input.WriteLine($"position fen {TablebaseService.ToFen(position)}");
            input.WriteLine($"go movetime {Math.Max(80, moveTimeMs)}");

            var timeoutMs = Math.Max(1400, moveTimeMs + 2000);
            var sw = Stopwatch.StartNew();
            string? bestMoveToken = null;
            var lastScore = 0;
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (!TryReadLine(output, 250, out var line)) continue;
                if (line is null) continue;

                if (line.StartsWith("info ", StringComparison.Ordinal))
                {
                    if (TryParseUciScore(line, out var parsed))
                        lastScore = parsed;
                    continue;
                }

                if (line.StartsWith("bestmove ", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2) bestMoveToken = parts[1];
                    break;
                }
            }

            input.WriteLine("quit");

            if (string.IsNullOrWhiteSpace(bestMoveToken) || bestMoveToken == "(none)")
                return false;
            if (!ChessMove.TryParseForPosition(bestMoveToken, position, out var parsedMove))
                return false;
            if (!position.GenerateLegalMoves().Contains(parsedMove))
                return false;

            move = parsedMove;
            score = lastScore;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            try
            {
                if (process is { HasExited: false })
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignora erro de término do processo externo.
            }
            process?.Dispose();
        }
    }

    private static bool TryParseUciScore(string line, out int score)
    {
        score = 0;
        var mateMatch = ScoreMateRegex.Match(line);
        if (mateMatch.Success && int.TryParse(mateMatch.Groups[1].Value, out var mate))
        {
            score = mate > 0 ? MateScore - Math.Abs(mate) * 2 : -MateScore + Math.Abs(mate) * 2;
            return true;
        }

        var cpMatch = ScoreCpRegex.Match(line);
        if (!cpMatch.Success || !int.TryParse(cpMatch.Groups[1].Value, out var cp))
            return false;
        score = cp;
        return true;
    }

    private static string ResolveEngineCommand()
    {
        var env1 = Environment.GetEnvironmentVariable("CHESSTRAINER_STOCKFISH_PATH");
        if (!string.IsNullOrWhiteSpace(env1)) return env1;

        var env2 = Environment.GetEnvironmentVariable("STOCKFISH_PATH");
        if (!string.IsNullOrWhiteSpace(env2)) return env2;

        var app = AppContext.BaseDirectory;
        var localCandidates = new[]
        {
            Path.Combine(app, "stockfish.exe"),
            Path.Combine(app, "engines", "stockfish.exe"),
            Path.Combine(Environment.CurrentDirectory, "stockfish.exe")
        };
        foreach (var c in localCandidates)
            if (File.Exists(c))
                return c;

        // fallback para engine instalada no PATH
        return "stockfish";
    }

    private static bool WaitForToken(StreamReader output, string token, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (!TryReadLine(output, 200, out var line)) continue;
            if (line is null) continue;
            if (line.Contains(token, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool TryReadLine(StreamReader output, int timeoutMs, out string? line)
    {
        line = null;
        try
        {
            var task = output.ReadLineAsync();
            if (!task.Wait(timeoutMs)) return false;
            line = task.Result;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
