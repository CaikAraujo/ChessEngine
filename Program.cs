using System.Globalization;
using System.Windows.Forms;

namespace ChessTrainer;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new ChessForm());
    }
}

internal sealed class ChessForm : Form
{
    private readonly record struct HistoryEntry(Position Position, int BestMoves, int ExcellentMoves, int Errors, int Blunders);

    private readonly Button[,] _squares = new Button[8, 8];
    private readonly Label _statusLabel = new();
    private readonly Label _turnLabel = new();
    private readonly ListBox _movesList = new();
    private readonly Button _newGameButton = new();
    private readonly Button _undoButton = new();
    private readonly CheckBox _showHintCheck = new();
    private readonly CheckBox _strongAntiDrawCheck = new();
    private readonly Label _hintLabel = new();
    private readonly CheckBox _rotateBoardCheck = new();
    private readonly Label _accuracyLabel = new();

    private Position _position = Position.CreateInitial();
    private int _selectedSquare = -1;
    private ChessMove? _bestMoveHint;
    private int _bestMoveHintScore;
    private ulong _bestMoveHintKey;
    private bool _hasBestHint;
    private CancellationTokenSource? _hintCts;
    private bool _boardRotated;
    private int _bestMoves, _excellentMoves, _errors, _blunders;
    private readonly Stack<HistoryEntry> _history = new();

    private const int SearchDepth = 4;

    private int DisplayToBoard(int displayRow, int displayCol) =>
        _boardRotated ? (7 - displayRow) * 8 + (7 - displayCol) : displayRow * 8 + displayCol;
    private int RepetitionPenalty => _strongAntiDrawCheck.Checked ? 90 : 16;

    private static readonly Color DarkBg = Color.FromArgb(45, 52, 54);
    private static readonly Color SidebarBg = Color.FromArgb(53, 59, 72);
    private static readonly Color Accent = Color.FromArgb(0, 184, 148);
    private static readonly Color LightSquare = Color.FromArgb(218, 218, 193);
    private static readonly Color DarkSquare = Color.FromArgb(118, 150, 86);
    private static readonly Color SelectedSquare = Color.FromArgb(246, 246, 105);
    private static readonly Color LegalTarget = Color.FromArgb(186, 202, 68);
    private static readonly Color HintFrom = Color.FromArgb(129, 199, 132);
    private static readonly Color HintTo = Color.FromArgb(102, 187, 106);
    private static readonly Color WhitePieceColor = Color.FromArgb(220, 20, 60);
    private static readonly Color BlackPieceColor = Color.FromArgb(30, 30, 30);

    public ChessForm()
    {
        Text = "ChessTrainer";
        Width = 820;
        Height = 640;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = DarkBg;
        ForeColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 520));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        Controls.Add(root);

        var boardPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            BackColor = DarkBg
        };
        var board = BuildBoardPanel();
        boardPanel.Controls.Add(board);
        root.Controls.Add(boardPanel, 0, 0);

        var side = BuildSidePanel();
        root.Controls.Add(side, 1, 0);

        _newGameButton.Click += (_, _) => StartNewGame();
        _undoButton.Click += (_, _) => UndoLastMove();
        _showHintCheck.CheckedChanged += (_, _) => RefreshHint();
        _strongAntiDrawCheck.CheckedChanged += (_, _) => RefreshHint();
        _rotateBoardCheck.CheckedChanged += (_, _) => { _boardRotated = _rotateBoardCheck.Checked; Render(); RefreshHint(); };

        StartNewGame();
    }

    private Panel BuildSidePanel()
    {
        var side = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            BackColor = SidebarBg
        };

        var turnBox = new GroupBox
        {
            Text = " Turno ",
            ForeColor = Color.White,
            BackColor = SidebarBg,
            Font = new Font("Segoe UI", 11, FontStyle.Bold),
            Dock = DockStyle.Top,
            Height = 56,
            Padding = new Padding(10, 8, 10, 4)
        };
        turnBox.Controls.Add(_turnLabel);
        _turnLabel.Dock = DockStyle.Fill;
        _turnLabel.Font = new Font("Segoe UI", 14, FontStyle.Bold);
        _turnLabel.ForeColor = Accent;
        _turnLabel.TextAlign = ContentAlignment.MiddleCenter;

        var rotateBox = new GroupBox
        {
            Text = " Tabuleiro ",
            ForeColor = Color.White,
            BackColor = SidebarBg,
            Font = new Font("Segoe UI", 10),
            Dock = DockStyle.Top,
            Height = 48,
            Padding = new Padding(10, 8, 10, 4)
        };
        _rotateBoardCheck.Text = "Girar (ver como pretas)";
        _rotateBoardCheck.ForeColor = Color.White;
        _rotateBoardCheck.Dock = DockStyle.Fill;
        _rotateBoardCheck.Font = new Font("Segoe UI", 9);
        rotateBox.Controls.Add(_rotateBoardCheck);

        var statusBox = new GroupBox
        {
            Text = " Status ",
            ForeColor = Color.White,
            BackColor = SidebarBg,
            Font = new Font("Segoe UI", 10),
            Dock = DockStyle.Top,
            Height = 96,
            Padding = new Padding(10, 8, 10, 4)
        };
        _accuracyLabel.Text = "Precisão: --";
        _accuracyLabel.Dock = DockStyle.Bottom;
        _accuracyLabel.Height = 20;
        _accuracyLabel.Font = new Font("Segoe UI", 9, FontStyle.Bold);
        _accuracyLabel.ForeColor = Accent;
        _accuracyLabel.TextAlign = ContentAlignment.MiddleLeft;
        statusBox.Controls.Add(_statusLabel);
        statusBox.Controls.Add(_accuracyLabel);
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.Font = new Font("Segoe UI", 9);
        _statusLabel.ForeColor = Color.FromArgb(220, 220, 220);
        _statusLabel.TextAlign = ContentAlignment.TopLeft;
        _statusLabel.AutoSize = false;

        var hintBox = new GroupBox
        {
            Text = " Melhor lance ",
            ForeColor = Color.White,
            BackColor = SidebarBg,
            Font = new Font("Segoe UI", 10),
            Dock = DockStyle.Top,
            Height = 90,
            Padding = new Padding(10, 8, 10, 4)
        };
        _showHintCheck.Text = "Mostrar melhor lance";
        _showHintCheck.Checked = true;
        _showHintCheck.ForeColor = Color.White;
        _showHintCheck.Dock = DockStyle.Top;
        _showHintCheck.Height = 28;
        _showHintCheck.Font = new Font("Segoe UI", 9);
        _strongAntiDrawCheck.Text = "Anti-empate forte";
        _strongAntiDrawCheck.Checked = false;
        _strongAntiDrawCheck.ForeColor = Color.White;
        _strongAntiDrawCheck.Dock = DockStyle.Top;
        _strongAntiDrawCheck.Height = 24;
        _strongAntiDrawCheck.Font = new Font("Segoe UI", 9);
        _hintLabel.Dock = DockStyle.Fill;
        _hintLabel.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        _hintLabel.ForeColor = HintTo;
        _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
        hintBox.Controls.Add(_hintLabel);
        hintBox.Controls.Add(_strongAntiDrawCheck);
        hintBox.Controls.Add(_showHintCheck);

        var movesBox = new GroupBox
        {
            Text = " Histórico de jogadas ",
            ForeColor = Color.White,
            BackColor = SidebarBg,
            Font = new Font("Segoe UI", 10),
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 12, 10, 8)
        };
        _movesList.Dock = DockStyle.Fill;
        _movesList.BackColor = Color.FromArgb(70, 76, 90);
        _movesList.ForeColor = Color.White;
        _movesList.Font = new Font("Consolas", 10);
        _movesList.BorderStyle = BorderStyle.None;
        movesBox.Controls.Add(_movesList);

        _newGameButton.Text = "Novo jogo";
        _newGameButton.Dock = DockStyle.Top;
        _newGameButton.Height = 40;
        _newGameButton.FlatStyle = FlatStyle.Flat;
        _newGameButton.BackColor = Accent;
        _newGameButton.ForeColor = Color.White;
        _newGameButton.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        _newGameButton.FlatAppearance.BorderSize = 0;
        _newGameButton.Cursor = Cursors.Hand;

        _undoButton.Text = "Desfazer jogada";
        _undoButton.Dock = DockStyle.Top;
        _undoButton.Height = 36;
        _undoButton.FlatStyle = FlatStyle.Flat;
        _undoButton.BackColor = Color.FromArgb(99, 110, 114);
        _undoButton.ForeColor = Color.White;
        _undoButton.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        _undoButton.FlatAppearance.BorderSize = 0;
        _undoButton.Cursor = Cursors.Hand;
        _undoButton.Enabled = false;

        side.Controls.Add(movesBox);
        side.Controls.Add(hintBox);
        side.Controls.Add(statusBox);
        side.Controls.Add(rotateBox);
        side.Controls.Add(turnBox);
        side.Controls.Add(_undoButton);
        side.Controls.Add(_newGameButton);

        return side;
    }

    private Control BuildBoardPanel()
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 8,
            ColumnCount = 8,
            BackColor = Color.FromArgb(80, 80, 80),
            Padding = new Padding(4),
            Margin = new Padding(0)
        };

        for (var i = 0; i < 8; i++)
        {
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 12.5f));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12.5f));
        }

        for (var r = 0; r < 8; r++)
        {
            for (var c = 0; c < 8; c++)
            {
                var squareIndex = r * 8 + c;
                var btn = new Button
                {
                    Dock = DockStyle.Fill,
                    Margin = new Padding(1),
                    Font = new Font("Segoe UI Symbol", 32, FontStyle.Regular),
                    FlatStyle = FlatStyle.Flat,
                    Tag = squareIndex,
                    Cursor = Cursors.Hand
                };
                btn.FlatAppearance.BorderSize = 0;
                btn.Click += OnSquareClick;
                _squares[r, c] = btn;
                table.Controls.Add(btn, c, r);
            }
        }

        return table;
    }

    private void StartNewGame()
    {
        _hintCts?.Cancel();
        _position = Position.CreateInitial();
        _selectedSquare = -1;
        _bestMoveHint = null;
        _bestMoveHintScore = 0;
        _bestMoveHintKey = 0;
        _hasBestHint = false;
        _bestMoves = _excellentMoves = _errors = _blunders = 0;
        _history.Clear();
        _movesList.Items.Clear();
        _undoButton.Enabled = false;
        _statusLabel.Text = "Clique numa peça e depois na casa de destino.";
        UpdateAccuracyLabel();
        Render();
        RefreshHint();
    }

    private void UndoLastMove()
    {
        if (_history.Count == 0) return;

        var entry = _history.Pop();
        _position = entry.Position;
        _bestMoves = entry.BestMoves;
        _excellentMoves = entry.ExcellentMoves;
        _errors = entry.Errors;
        _blunders = entry.Blunders;

        _selectedSquare = -1;
        _bestMoveHint = null;
        _hasBestHint = false;
        _bestMoveHintScore = 0;
        _bestMoveHintKey = 0;

        if (_movesList.Items.Count > 0)
            _movesList.Items.RemoveAt(_movesList.Items.Count - 1);

        _undoButton.Enabled = _history.Count > 0;
        _statusLabel.Text = "Última jogada desfeita.";
        UpdateAccuracyLabel();
        Render();
        RefreshHint();
    }

    private void OnSquareClick(object? sender, EventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not int clicked) return;

        var legalMoves = _position.GenerateLegalMoves();
        if (legalMoves.Count == 0)
        {
            UpdateGameEndStatus();
            return;
        }

        if (_selectedSquare < 0)
        {
            var piece = PieceAt(clicked);
            if (piece == '.' || IsWhitePiece(piece) != _position.WhiteToMove)
            {
                _statusLabel.Text = "É a vez das " + (_position.WhiteToMove ? "brancas" : "pretas") + ".";
                return;
            }

            var hasMove = legalMoves.Any(m => m.From == clicked);
            if (!hasMove)
            {
                _statusLabel.Text = "Essa peça não pode se mover.";
                return;
            }

            _selectedSquare = clicked;
            _statusLabel.Text = $"Selecionado: {ChessMove.SquareName(clicked)} — clique no destino.";
            Render();
            return;
        }

        var chosen = legalMoves.FirstOrDefault(m => m.From == _selectedSquare && m.To == clicked);
        if (chosen.IsEmpty)
        {
            var maybeOtherPiece = PieceAt(clicked);
            if (maybeOtherPiece != '.' && IsWhitePiece(maybeOtherPiece) == _position.WhiteToMove)
            {
                _selectedSquare = clicked;
                _statusLabel.Text = $"Selecionado: {ChessMove.SquareName(clicked)} — clique no destino.";
                Render();
                return;
            }

            _statusLabel.Text = "Movimento inválido.";
            return;
        }

        PlayMove(chosen, _position);
        _selectedSquare = -1;
        Render();
        RefreshHint();
    }

    private static (string symbol, string name) GetMoveQuality(int bestScore, int userScore)
    {
        var diff = bestScore - userScore;
        if (diff <= 0) return ("★", "Melhor");
        if (diff <= 50) return ("!", "Excelente");
        if (diff <= 200) return ("?", "Erro");
        return ("??", "Capivarada");
    }

    private void PlayMove(ChessMove move, Position posBefore)
    {
        var repetition = BuildRepetitionMap();
        _history.Push(new HistoryEntry(posBefore, _bestMoves, _excellentMoves, _errors, _blunders));
        _undoButton.Enabled = true;

        var posKey = Engine.PositionKey(posBefore);
        ChessMove bestMove;
        int bestScore;
        if (_hasBestHint && _bestMoveHint.HasValue && _bestMoveHintKey == posKey)
        {
            bestMove = _bestMoveHint.Value;
            bestScore = _bestMoveHintScore;
        }
        else
        {
            (bestMove, bestScore) = Engine.FindBestMoveAndScore(posBefore, SearchDepth, repetition, RepetitionPenalty);
        }

        // Score de qualidade usa profundidade menor para manter fluidez da UI.
        var qualityDepth = Math.Max(2, SearchDepth - 1);
        var userScore = move.Equals(bestMove)
            ? bestScore
            : Engine.EvaluateMove(posBefore, move, qualityDepth, repetition, RepetitionPenalty);
        var (symbol, qualityName) = GetMoveQuality(bestScore, userScore);

        if (symbol == "★") _bestMoves++;
        else if (symbol == "!") _excellentMoves++;
        else if (symbol == "?") _errors++;
        else _blunders++;
        Engine.LearnFromMove(posBefore, move, symbol);

        _position = posBefore.MakeMove(move);
        var side = _position.WhiteToMove ? "Pretas" : "Brancas";
        var moveText = $"{(_movesList.Items.Count + 1).ToString(CultureInfo.InvariantCulture).PadLeft(2)}. {side}  {move.ToExplicitString()}  {symbol}";
        _movesList.Items.Add(moveText);
        _movesList.TopIndex = _movesList.Items.Count - 1;
        _statusLabel.Text = $"Jogada: {move.ToExplicitString()}  {symbol} ({qualityName})";
        UpdateAccuracyLabel();
    }

    private void UpdateAccuracyLabel()
    {
        var total = _bestMoves + _excellentMoves + _errors + _blunders;
        var pct = total > 0 ? (int)Math.Round(100.0 * (_bestMoves + _excellentMoves) / total) : 0;
        _accuracyLabel.Text = $"Precisão: {pct}%  (★{_bestMoves} !{_excellentMoves} ?{_errors} ??{_blunders})";
    }

    private void RefreshHint()
    {
        _hintCts?.Cancel();
        _hintCts = new CancellationTokenSource();
        var cts = _hintCts;
        _bestMoveHint = null;
        _hasBestHint = false;
        _hintLabel.Text = "";

        if (!_showHintCheck.Checked) { Render(); return; }

        var legalMoves = _position.GenerateLegalMoves();
        if (legalMoves.Count == 0) { Render(); return; }

        _hintLabel.Text = "Calculando melhor lance...";
        Render();

        var snapshot = _position;
        var snapshotKey = Engine.PositionKey(snapshot);
        var repetition = BuildRepetitionMap();
        _ = Task.Run(() =>
        {
            var (best, bestScore) = Engine.FindBestMoveAndScore(snapshot, SearchDepth, repetition, RepetitionPenalty);
            if (best.IsEmpty || cts.Token.IsCancellationRequested) return;
            BeginInvoke(() =>
            {
                if (cts.Token.IsCancellationRequested) return;
                _bestMoveHint = best;
                _bestMoveHintScore = bestScore;
                _bestMoveHintKey = snapshotKey;
                _hasBestHint = true;
                _hintLabel.Text = $"Melhor lance: {best.ToExplicitString()}";
                Render();
            });
        }, cts.Token);
    }

    private Dictionary<ulong, int> BuildRepetitionMap()
    {
        var map = new Dictionary<ulong, int>();
        foreach (var h in _history)
        {
            var key = Engine.PositionKey(h.Position);
            map.TryGetValue(key, out var c);
            map[key] = c + 1;
        }

        var currentKey = Engine.PositionKey(_position);
        map.TryGetValue(currentKey, out var cur);
        map[currentKey] = cur + 1;
        return map;
    }

    private void UpdateGameEndStatus()
    {
        var legalMoves = _position.GenerateLegalMoves();
        if (legalMoves.Count > 0) return;

        var inCheck = _position.IsInCheck(_position.WhiteToMove);
        if (inCheck)
        {
            _statusLabel.Text = _position.WhiteToMove ? "Xeque-mate! Pretas venceram." : "Xeque-mate! Brancas venceram.";
        }
        else
        {
            _statusLabel.Text = "Empate (afogamento).";
        }
    }

    private char PieceAt(int square)
    {
        var r = square / 8;
        var c = square % 8;
        return _position.Board[r, c];
    }

    private static bool IsWhitePiece(char p) => p != '.' && char.IsUpper(p);

    private void Render()
    {
        HashSet<int> highlightedTargets = new();
        if (_selectedSquare >= 0)
        {
            var legalMoves = _position.GenerateLegalMoves();
            highlightedTargets = legalMoves.Where(m => m.From == _selectedSquare).Select(m => m.To).ToHashSet();
        }

        var hintFrom = _bestMoveHint?.From ?? -1;
        var hintTo = _bestMoveHint?.To ?? -1;

        for (var r = 0; r < 8; r++)
        {
            for (var c = 0; c < 8; c++)
            {
                var boardSquare = DisplayToBoard(r, c);
                var br = boardSquare / 8;
                var bc = boardSquare % 8;
                var piece = _position.Board[br, bc];
                var btn = _squares[r, c];
                btn.Tag = boardSquare;
                btn.Text = PieceToUnicode(piece);
                btn.ForeColor = piece == '.' ? BaseSquareColor(r, c) : (char.IsUpper(piece) ? WhitePieceColor : BlackPieceColor);
                btn.BackColor = BaseSquareColor(r, c);

                if (_selectedSquare == boardSquare) btn.BackColor = SelectedSquare;
                else if (highlightedTargets.Contains(boardSquare)) btn.BackColor = LegalTarget;
                else if (boardSquare == hintFrom) btn.BackColor = HintFrom;
                else if (boardSquare == hintTo) btn.BackColor = HintTo;
            }
        }

        _turnLabel.Text = _position.WhiteToMove ? "Brancas" : "Pretas";
    }

    private static Color BaseSquareColor(int r, int c)
    {
        var dark = ((r + c) % 2) == 1;
        return dark ? DarkSquare : LightSquare;
    }

    private static string PieceToUnicode(char piece) => piece switch
    {
        // Usa o mesmo desenho preenchido para ambos os lados.
        // A diferenciação visual fica por conta da cor.
        'K' => "♚",
        'Q' => "♛",
        'R' => "♜",
        'B' => "♝",
        'N' => "♞",
        'P' => "♟",
        'k' => "♚",
        'q' => "♛",
        'r' => "♜",
        'b' => "♝",
        'n' => "♞",
        'p' => "♟",
        _ => ""
    };
}

internal readonly record struct ChessMove(int From, int To, char Promotion = '\0')
{
    public bool IsEmpty => From < 0 || To < 0;

    public static bool TryParse(string input, out ChessMove move)
    {
        move = new ChessMove(-1, -1);
        if (input.Length < 4) return false;

        var from = ParseSquare(input[..2]);
        var to = ParseSquare(input.Substring(2, 2));
        if (from < 0 || to < 0) return false;

        char promo = '\0';
        if (input.Length >= 5)
        {
            promo = char.ToUpperInvariant(input[4]);
            if ("QRBN".IndexOf(promo, StringComparison.Ordinal) < 0) promo = 'Q';
        }

        move = new ChessMove(from, to, promo);
        return true;
    }

    private static int ParseSquare(string sq)
    {
        if (sq.Length != 2) return -1;
        var file = char.ToLowerInvariant(sq[0]) - 'a';
        var rank = sq[1] - '1';
        if (file is < 0 or > 7 || rank is < 0 or > 7) return -1;
        var row = 7 - rank;
        return row * 8 + file;
    }

    public static string SquareName(int idx)
    {
        var row = idx / 8;
        var col = idx % 8;
        var file = (char)('a' + col);
        var rank = (char)('8' - row);
        return string.Create(CultureInfo.InvariantCulture, $"{file}{rank}");
    }

    public static string SquareNameUpper(int idx)
    {
        var s = SquareName(idx);
        return $"{char.ToUpperInvariant(s[0])}{s[1]}";
    }

    public string ToExplicitString()
    {
        var from = SquareNameUpper(From);
        var to = SquareNameUpper(To);
        var promo = Promotion != '\0' ? $" → {char.ToUpperInvariant(Promotion)}" : "";
        return $"de {from} para {to}{promo}";
    }

    public override string ToString()
    {
        var s = SquareName(From) + SquareName(To);
        if (Promotion != '\0') s += char.ToLowerInvariant(Promotion);
        return s;
    }
}

internal sealed class Position
{
    public char[,] Board { get; }
    public bool WhiteToMove { get; }

    private Position(char[,] board, bool whiteToMove)
    {
        Board = board;
        WhiteToMove = whiteToMove;
    }

    public static Position CreateInitial()
    {
        var rows = new[]
        {
            "rnbqkbnr",
            "pppppppp",
            "........",
            "........",
            "........",
            "........",
            "PPPPPPPP",
            "RNBQKBNR"
        };

        var b = new char[8, 8];
        for (var r = 0; r < 8; r++)
        for (var c = 0; c < 8; c++)
            b[r, c] = rows[r][c];
        return new Position(b, true);
    }

    public Position MakeMove(ChessMove m)
    {
        var clone = (char[,])Board.Clone();
        var fr = m.From / 8; var fc = m.From % 8;
        var tr = m.To / 8; var tc = m.To % 8;
        var piece = clone[fr, fc];
        clone[fr, fc] = '.';

        if ((piece == 'P' && tr == 0) || (piece == 'p' && tr == 7))
        {
            var promo = m.Promotion == '\0' ? 'Q' : m.Promotion;
            piece = char.IsUpper(piece) ? char.ToUpperInvariant(promo) : char.ToLowerInvariant(promo);
        }

        clone[tr, tc] = piece;
        return new Position(clone, !WhiteToMove);
    }

    public List<ChessMove> GenerateLegalMoves()
    {
        var pseudo = GeneratePseudoMoves(WhiteToMove);
        var legal = new List<ChessMove>(pseudo.Count);
        foreach (var move in pseudo)
        {
            var next = MakeMove(move);
            if (!next.IsInCheck(!next.WhiteToMove))
                legal.Add(move);
        }
        return legal;
    }

    public bool IsInCheck(bool whiteKing)
    {
        var kingSq = FindKingSquare(whiteKing);
        if (kingSq < 0) return true;
        return IsSquareAttacked(kingSq / 8, kingSq % 8, !whiteKing);
    }

    public int FindKingSquare(bool whiteKing)
    {
        var king = whiteKing ? 'K' : 'k';
        for (var r = 0; r < 8; r++)
        for (var c = 0; c < 8; c++)
            if (Board[r, c] == king) return r * 8 + c;
        return -1;
    }

    public int CountKingSafeMoves(bool whiteKing)
    {
        var sq = FindKingSquare(whiteKing);
        if (sq < 0) return 0;

        var r = sq / 8;
        var c = sq % 8;
        var safe = 0;
        for (var dr = -1; dr <= 1; dr++)
        for (var dc = -1; dc <= 1; dc++)
        {
            if (dr == 0 && dc == 0) continue;
            var tr = r + dr;
            var tc = c + dc;
            if (tr is < 0 or > 7 || tc is < 0 or > 7) continue;

            var target = Board[tr, tc];
            if (target != '.' && char.IsUpper(target) == whiteKing) continue;
            if (!IsSquareAttacked(tr, tc, !whiteKing)) safe++;
        }

        return safe;
    }

    private bool IsSquareAttacked(int row, int col, bool byWhite)
    {
        var moves = GeneratePseudoMoves(byWhite, attacksOnly: true);
        return moves.Any(m => m.To == row * 8 + col);
    }

    private List<ChessMove> GeneratePseudoMoves(bool white, bool attacksOnly = false)
    {
        var moves = new List<ChessMove>(64);
        for (var r = 0; r < 8; r++)
        {
            for (var c = 0; c < 8; c++)
            {
                var p = Board[r, c];
                if (p == '.') continue;
                if (char.IsUpper(p) != white) continue;
                AddPieceMoves(moves, r, c, p, attacksOnly);
            }
        }
        return moves;
    }

    private void AddPieceMoves(List<ChessMove> moves, int r, int c, char p, bool attacksOnly)
    {
        var isWhite = char.IsUpper(p);
        var lower = char.ToLowerInvariant(p);

        void TryAdd(int tr, int tc, bool captureOnly = false)
        {
            if (tr is < 0 or > 7 || tc is < 0 or > 7) return;
            var target = Board[tr, tc];
            if (target == '.')
            {
                if (!captureOnly && !attacksOnly)
                    moves.Add(new ChessMove(r * 8 + c, tr * 8 + tc));
                else if (attacksOnly && captureOnly)
                    moves.Add(new ChessMove(r * 8 + c, tr * 8 + tc));
                return;
            }
            if (char.IsUpper(target) != isWhite)
                moves.Add(new ChessMove(r * 8 + c, tr * 8 + tc));
        }

        if (lower == 'p')
        {
            var dir = isWhite ? -1 : 1;
            var startRow = isWhite ? 6 : 1;
            var one = r + dir;
            var two = r + 2 * dir;

            if (!attacksOnly && one is >= 0 and <= 7 && Board[one, c] == '.')
            {
                moves.Add(new ChessMove(r * 8 + c, one * 8 + c));
                if (r == startRow && Board[two, c] == '.')
                    moves.Add(new ChessMove(r * 8 + c, two * 8 + c));
            }

            TryAdd(r + dir, c - 1, captureOnly: true);
            TryAdd(r + dir, c + 1, captureOnly: true);
            return;
        }

        if (lower == 'n')
        {
            var jumps = new (int dr, int dc)[] { (-2, -1), (-2, 1), (-1, -2), (-1, 2), (1, -2), (1, 2), (2, -1), (2, 1) };
            foreach (var (dr, dc) in jumps) TryAdd(r + dr, c + dc);
            return;
        }

        if (lower == 'k')
        {
            for (var dr = -1; dr <= 1; dr++)
            for (var dc = -1; dc <= 1; dc++)
                if (dr != 0 || dc != 0) TryAdd(r + dr, c + dc);
            return;
        }

        var dirs = lower switch
        {
            'b' => new (int dr, int dc)[] { (-1, -1), (-1, 1), (1, -1), (1, 1) },
            'r' => new (int dr, int dc)[] { (-1, 0), (1, 0), (0, -1), (0, 1) },
            _ => new (int dr, int dc)[] { (-1, -1), (-1, 1), (1, -1), (1, 1), (-1, 0), (1, 0), (0, -1), (0, 1) }
        };

        foreach (var (dr, dc) in dirs)
        {
            var tr = r + dr;
            var tc = c + dc;
            while (tr is >= 0 and <= 7 && tc is >= 0 and <= 7)
            {
                var target = Board[tr, tc];
                if (target == '.')
                {
                    if (!attacksOnly) moves.Add(new ChessMove(r * 8 + c, tr * 8 + tc));
                }
                else
                {
                    if (char.IsUpper(target) != isWhite)
                        moves.Add(new ChessMove(r * 8 + c, tr * 8 + tc));
                    break;
                }
                tr += dr;
                tc += dc;
            }
        }
    }
}

internal static class Engine
{
    private readonly record struct TTEntry(int Depth, int Score);
    private static readonly Dictionary<ulong, Dictionary<ChessMove, int>> LearnedMoveWeights = new();

    public static ChessMove FindBestMove(Position pos, int depth)
    {
        var (move, _) = FindBestMoveAndScore(pos, depth, null, 16);
        return move;
    }

    public static ulong PositionKey(Position pos)
    {
        unchecked
        {
            ulong hash = 1469598103934665603UL;
            for (var r = 0; r < 8; r++)
            for (var c = 0; c < 8; c++)
            {
                hash ^= (byte)pos.Board[r, c];
                hash *= 1099511628211UL;
            }
            hash ^= pos.WhiteToMove ? 1UL : 0UL;
            hash *= 1099511628211UL;
            return hash;
        }
    }

    public static (ChessMove move, int score) FindBestMoveAndScore(
        Position pos,
        int depth,
        Dictionary<ulong, int>? repetitionMap,
        int repetitionPenalty)
    {
        var legalMoves = pos.GenerateLegalMoves();
        if (legalMoves.Count == 0) return (new ChessMove(-1, -1), 0);

        var bestScore = int.MinValue + 1;
        var bestMove = legalMoves[0];
        var tt = new Dictionary<ulong, TTEntry>(4096);
        var repetition = repetitionMap is null ? new Dictionary<ulong, int>() : new Dictionary<ulong, int>(repetitionMap);
        OrderMoves(pos, legalMoves);

        foreach (var move in legalMoves)
        {
            var next = pos.MakeMove(move);
            var score = -Negamax(next, depth - 1, -1_000_000, 1_000_000, tt, repetition, repetitionPenalty);
            if (score > bestScore)
            {
                bestScore = score;
                bestMove = move;
            }
        }

        return (bestMove, bestScore);
    }

    public static int EvaluateMove(
        Position pos,
        ChessMove move,
        int depth,
        Dictionary<ulong, int>? repetitionMap,
        int repetitionPenalty)
    {
        var next = pos.MakeMove(move);
        var tt = new Dictionary<ulong, TTEntry>(2048);
        var repetition = repetitionMap is null ? new Dictionary<ulong, int>() : new Dictionary<ulong, int>(repetitionMap);
        return -Negamax(next, depth - 1, -1_000_000, 1_000_000, tt, repetition, repetitionPenalty);
    }

    public static void LearnFromMove(Position pos, ChessMove move, string qualitySymbol)
    {
        var delta = qualitySymbol switch
        {
            "★" => 3,
            "!" => 2,
            "?" => -1,
            "??" => -2,
            _ => 0
        };
        if (delta == 0) return;

        var key = PositionKey(pos);
        if (!LearnedMoveWeights.TryGetValue(key, out var map))
        {
            map = new Dictionary<ChessMove, int>();
            LearnedMoveWeights[key] = map;
        }

        map.TryGetValue(move, out var current);
        var updated = Math.Clamp(current + delta, -20, 20);
        map[move] = updated;
    }

    private static int Negamax(
        Position pos,
        int depth,
        int alpha,
        int beta,
        Dictionary<ulong, TTEntry> tt,
        Dictionary<ulong, int> repetition,
        int repetitionPenalty)
    {
        var posHash = PositionKey(pos);
        repetition.TryGetValue(posHash, out var seen);
        if (seen >= 2) return -repetitionPenalty; // Desestimula repetição que tende a empate.
        repetition[posHash] = seen + 1;

        if (depth == 0)
        {
            var eval = Evaluate(pos);
            repetition[posHash] = seen;
            return pos.WhiteToMove ? eval : -eval;
        }

        var key = PositionKey(pos) ^ ((ulong)depth << 1);
        if (tt.TryGetValue(key, out var cached) && cached.Depth >= depth)
        {
            repetition[posHash] = seen;
            return cached.Score;
        }

        var legalMoves = pos.GenerateLegalMoves();
        if (legalMoves.Count == 0)
        {
            repetition[posHash] = seen;
            if (pos.IsInCheck(pos.WhiteToMove)) return -100_000 + (4 - depth);
            return 0;
        }

        OrderMoves(pos, legalMoves);
        var best = int.MinValue + 1;
        foreach (var move in legalMoves)
        {
            var child = pos.MakeMove(move);
            var score = -Negamax(child, depth - 1, -beta, -alpha, tt, repetition, repetitionPenalty);
            if (score > best) best = score;
            if (best > alpha) alpha = best;
            if (alpha >= beta) break;
        }
        tt[key] = new TTEntry(depth, best);
        repetition[posHash] = seen;
        return best;
    }

    private static void OrderMoves(Position pos, List<ChessMove> moves)
    {
        static int PieceValue(char p) => char.ToLowerInvariant(p) switch
        {
            'p' => 100, 'n' => 320, 'b' => 330, 'r' => 500, 'q' => 900, 'k' => 20_000, _ => 0
        };

        int Score(ChessMove m)
        {
            var fr = m.From / 8; var fc = m.From % 8;
            var tr = m.To / 8; var tc = m.To % 8;
            var attacker = pos.Board[fr, fc];
            var target = pos.Board[tr, tc];

            var score = 0;
            if (target != '.')
                score += 10_000 + PieceValue(target) - PieceValue(attacker) / 10;
            if (m.Promotion != '\0')
                score += 8_000;

            // Bônus pequeno por centralização para ajudar ordenação.
            score += 14 - (Math.Abs(3 - tr) + Math.Abs(3 - tc)) * 2;

            // Aprendizado adaptativo: prioriza padrões bons do usuário para a mesma posição.
            var key = PositionKey(pos);
            if (LearnedMoveWeights.TryGetValue(key, out var map) && map.TryGetValue(m, out var bias))
                score += bias * 30;

            return score;
        }

        moves.Sort((a, b) => Score(b).CompareTo(Score(a)));
    }

    private static readonly int[] PawnTable =
    {
        0, 0, 0, 0, 0, 0, 0, 0,
        50, 50, 50, 50, 50, 50, 50, 50,
        10, 10, 20, 30, 30, 20, 10, 10,
        5, 5, 10, 25, 25, 10, 5, 5,
        0, 0, 0, 20, 20, 0, 0, 0,
        5, -5, -10, 0, 0, -10, -5, 5,
        5, 10, 10, -20, -20, 10, 10, 5,
        0, 0, 0, 0, 0, 0, 0, 0
    };

    private static readonly int[] KnightTable =
    {
        -50, -40, -30, -30, -30, -30, -40, -50,
        -40, -20, 0, 0, 0, 0, -20, -40,
        -30, 0, 10, 15, 15, 10, 0, -30,
        -30, 5, 15, 20, 20, 15, 5, -30,
        -30, 0, 15, 20, 20, 15, 0, -30,
        -30, 5, 10, 15, 15, 10, 5, -30,
        -40, -20, 0, 5, 5, 0, -20, -40,
        -50, -40, -30, -30, -30, -30, -40, -50
    };

    private static readonly int[] KingMidTable =
    {
        -30, -40, -40, -50, -50, -40, -40, -30,
        -30, -40, -40, -50, -50, -40, -40, -30,
        -30, -40, -40, -50, -50, -40, -40, -30,
        -30, -40, -40, -50, -50, -40, -40, -30,
        -20, -30, -30, -40, -40, -30, -30, -20,
        -10, -20, -20, -20, -20, -20, -20, -10,
        20, 20, 0, 0, 0, 0, 20, 20,
        20, 30, 10, 0, 0, 10, 30, 20
    };

    private static int Pst(char piece, int sq, bool white)
    {
        var idx = white ? 63 - sq : sq;
        return char.ToLowerInvariant(piece) switch
        {
            'p' => PawnTable[idx],
            'n' => KnightTable[idx],
            'k' => KingMidTable[idx],
            _ => 0
        };
    }

    private static int Evaluate(Position pos)
    {
        var score = 0;
        for (var r = 0; r < 8; r++)
        for (var c = 0; c < 8; c++)
        {
            var p = pos.Board[r, c];
            if (p == '.') continue;
            var sq = r * 8 + c;
            var isWhite = char.IsUpper(p);
            var baseVal = char.ToLowerInvariant(p) switch
            {
                'p' => 100,
                'n' => 320,
                'b' => 330,
                'r' => 500,
                'q' => 900,
                'k' => 20_000,
                _ => 0
            };
            var total = baseVal + Pst(p, sq, isWhite);
            score += isWhite ? total : -total;
        }

        // Heurística de cerco do rei: reduzir casas seguras do rei adversário.
        var whiteKingSafe = pos.CountKingSafeMoves(true);
        var blackKingSafe = pos.CountKingSafeMoves(false);
        score += (whiteKingSafe - blackKingSafe) * 12;

        return score;
    }
}
