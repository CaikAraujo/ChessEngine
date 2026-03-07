using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace ChessTrainer;

internal static class TablebaseService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMilliseconds(1400)
    };

    private const int TablebasePieceLimit = 7;
    private const int MateScore = 900_000;

    public static bool TryProbe(Position position, out ChessMove move, out int score)
    {
        move = default;
        score = 0;

        if (CountPieces(position) > TablebasePieceLimit)
            return false;

        var legalMoves = position.GenerateLegalMoves();
        if (legalMoves.Count == 0)
            return false;

        try
        {
            var fen = ToFen(position);
            var url = $"https://tablebase.lichess.ovh/standard?fen={Uri.EscapeDataString(fen)}";
            var json = Http.GetStringAsync(url).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);

            if (!doc.RootElement.TryGetProperty("moves", out var movesNode) || movesNode.ValueKind != JsonValueKind.Array)
                return false;

            var found = false;
            var bestScore = int.MinValue;
            ChessMove bestMove = default;

            foreach (var item in movesNode.EnumerateArray())
            {
                if (!item.TryGetProperty("uci", out var uciNode)) continue;
                var uci = uciNode.GetString();
                if (string.IsNullOrWhiteSpace(uci)) continue;
                if (!ChessMove.TryParseForPosition(uci, position, out var parsed)) continue;
                if (!legalMoves.Contains(parsed)) continue;

                var mate = item.TryGetProperty("mate", out var mateNode) && mateNode.ValueKind == JsonValueKind.Number
                    ? mateNode.GetInt32()
                    : (int?)null;
                var dtz = item.TryGetProperty("dtz", out var dtzNode) && dtzNode.ValueKind == JsonValueKind.Number
                    ? dtzNode.GetInt32()
                    : (int?)null;
                var category = item.TryGetProperty("category", out var catNode) && catNode.ValueKind == JsonValueKind.String
                    ? catNode.GetString()
                    : null;

                var candidate = ScoreFromTablebase(mate, dtz, category);
                if (!found || candidate > bestScore)
                {
                    found = true;
                    bestScore = candidate;
                    bestMove = parsed;
                }
            }

            if (!found) return false;

            move = bestMove;
            score = bestScore;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string ToFen(Position position)
    {
        var sb = new StringBuilder(96);
        for (var r = 0; r < 8; r++)
        {
            var empty = 0;
            for (var c = 0; c < 8; c++)
            {
                var p = position.Board[r, c];
                if (p == '.')
                {
                    empty++;
                    continue;
                }

                if (empty > 0)
                {
                    sb.Append(empty);
                    empty = 0;
                }
                sb.Append(p);
            }

            if (empty > 0) sb.Append(empty);
            if (r < 7) sb.Append('/');
        }

        sb.Append(position.WhiteToMove ? " w " : " b ");

        var castling = new StringBuilder(4);
        if (position.WhiteCanCastleKingSide) castling.Append('K');
        if (position.WhiteCanCastleQueenSide) castling.Append('Q');
        if (position.BlackCanCastleKingSide) castling.Append('k');
        if (position.BlackCanCastleQueenSide) castling.Append('q');
        sb.Append(castling.Length == 0 ? "-" : castling.ToString());

        // Não rastreamos en passant/halfmove/fullmove ainda.
        sb.Append(" - 0 1");
        return sb.ToString();
    }

    private static int ScoreFromTablebase(int? mate, int? dtz, string? category)
    {
        if (mate.HasValue)
        {
            var m = mate.Value;
            return m > 0 ? MateScore - Math.Abs(m) * 2 : -MateScore + Math.Abs(m) * 2;
        }

        var d = Math.Min(200, Math.Abs(dtz ?? 0));
        return category switch
        {
            "win" => 42_000 - d * 9,
            "cursed-win" => 32_000 - d * 8,
            "blessed-loss" => -30_000 + d * 8,
            "loss" => -42_000 + d * 9,
            _ => 0
        };
    }

    private static int CountPieces(Position position)
    {
        var pieces = 0;
        for (var r = 0; r < 8; r++)
        for (var c = 0; c < 8; c++)
            if (position.Board[r, c] != '.')
                pieces++;
        return pieces;
    }
}
