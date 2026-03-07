using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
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
    private readonly record struct SideStats(
        int Brilliant,
        int Best,
        int Excellent,
        int Good,
        int Inaccuracies,
        int Mistakes,
        int Blunders)
    {
        public int Total => Brilliant + Best + Excellent + Good + Inaccuracies + Mistakes + Blunders;
        public int AccuracyPercent
        {
            get
            {
                var weighted = Brilliant * 1.00
                               + Best * 1.00
                               + Excellent * 0.85
                               + Good * 0.65
                               + Inaccuracies * 0.40
                               + Mistakes * 0.15;
                return Total > 0 ? (int)Math.Round(100.0 * weighted / Total) : 0;
            }
        }

        public SideStats Add(string symbol) => symbol switch
        {
            "!!" => this with { Brilliant = Brilliant + 1 },
            "★" => this with { Best = Best + 1 },
            "!" => this with { Excellent = Excellent + 1 },
            "·" => this with { Good = Good + 1 },
            "?" => this with { Inaccuracies = Inaccuracies + 1 },
            "??" => this with { Mistakes = Mistakes + 1 },
            _ => this with { Blunders = Blunders + 1 }
        };
    }

    private readonly record struct HistoryEntry(
        Position Position,
        SideStats WhiteStats,
        SideStats BlackStats);

    private readonly Button[,] _squares = new Button[8, 8];
    private readonly Label _statusLabel = new();
    private readonly Label _turnLabel = new();
    private readonly ListBox _movesList = new();
    private readonly Button _newGameButton = new();
    private readonly Button _undoButton = new();
    private readonly CheckBox _showHintCheck = new();
    private readonly CheckBox _strongAntiDrawCheck = new();
    private readonly CheckBox _mateInFewMovesCheck = new();
    private readonly CheckBox _proEngineCheck = new();
    private readonly CheckBox _engineVsHumanCheck = new();
    private readonly Label _hintLabel = new();
    private readonly CheckBox _rotateBoardCheck = new();
    private readonly Label _accuracyLabel = new();
    private readonly Label _rankingWhiteLabel = new();
    private readonly Label _rankingBlackLabel = new();

    private Position _position = Position.CreateInitial();
    private int _selectedSquare = -1;
    private ChessMove? _bestMoveHint;
    private int _bestMoveHintScore;
    private ulong _bestMoveHintKey;
    private bool _hasBestHint;
    private CancellationTokenSource? _hintCts;
    private CancellationTokenSource? _engineMoveCts;
    private bool _boardRotated;
    private SideStats _whiteStats;
    private SideStats _blackStats;
    private readonly Stack<HistoryEntry> _history = new();

    private const int MaxSearchDepth = 8;
    private const int HintTimeMs = 250;
    private const int EvalTimeMs = 350;

    private int DisplayToBoard(int displayRow, int displayCol) =>
        _boardRotated ? (7 - displayRow) * 8 + (7 - displayCol) : displayRow * 8 + displayCol;
    private bool PlayerSideIsWhite => !_boardRotated;
    private bool IsPlayerSideToMove(Position position) => position.WhiteToMove == PlayerSideIsWhite;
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
        Engine.LoadLearning();
        Text = "ChessTrainer";
        Width = 980;
        Height = 700;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = DarkBg;
        ForeColor = Color.White;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimumSize = new Size(920, 660);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
        Controls.Add(root);

        var boardPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14),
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
        _mateInFewMovesCheck.CheckedChanged += (_, _) => RefreshHint();
        _proEngineCheck.CheckedChanged += (_, _) => RefreshHint();
        _engineVsHumanCheck.CheckedChanged += (_, _) => OnEngineVsHumanToggled();
        _rotateBoardCheck.CheckedChanged += (_, _) => { _boardRotated = _rotateBoardCheck.Checked; Render(); RefreshHint(); };
        FormClosing += (_, _) => Engine.SaveLearning();

        StartNewGame();
    }

    private Panel BuildSidePanel()
    {
        var side = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            BackColor = SidebarBg,
            AutoScroll = true
        };

        var turnBox = new GroupBox
        {
            Text = " Turno ",
            ForeColor = Color.White,
            BackColor = SidebarBg,
            Font = new Font("Segoe UI", 11, FontStyle.Bold),
            Dock = DockStyle.Top,
            Height = 64,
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
            Height = 58,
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
            Height = 118,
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
            Height = 192,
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
        _mateInFewMovesCheck.Text = "Mate em poucas jogadas";
        _mateInFewMovesCheck.Checked = false;
        _mateInFewMovesCheck.ForeColor = Color.White;
        _mateInFewMovesCheck.Dock = DockStyle.Top;
        _mateInFewMovesCheck.Height = 24;
        _mateInFewMovesCheck.Font = new Font("Segoe UI", 9);
        _proEngineCheck.Text = "Modo Pro (Stockfish/UCI)";
        _proEngineCheck.Checked = false;
        _proEngineCheck.ForeColor = Color.White;
        _proEngineCheck.Dock = DockStyle.Top;
        _proEngineCheck.Height = 24;
        _proEngineCheck.Font = new Font("Segoe UI", 9);
        _engineVsHumanCheck.Text = "Máquina joga do meu lado";
        _engineVsHumanCheck.Checked = false;
        _engineVsHumanCheck.ForeColor = Color.White;
        _engineVsHumanCheck.Dock = DockStyle.Top;
        _engineVsHumanCheck.Height = 24;
        _engineVsHumanCheck.Font = new Font("Segoe UI", 9);
        _hintLabel.Dock = DockStyle.Fill;
        _hintLabel.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        _hintLabel.ForeColor = HintTo;
        _hintLabel.TextAlign = ContentAlignment.TopLeft;
        _hintLabel.AutoEllipsis = true;
        hintBox.Controls.Add(_hintLabel);
        hintBox.Controls.Add(_engineVsHumanCheck);
        hintBox.Controls.Add(_proEngineCheck);
        hintBox.Controls.Add(_mateInFewMovesCheck);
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
        _movesList.Font = new Font("Consolas", 10.5f);
        _movesList.BorderStyle = BorderStyle.None;
        movesBox.Controls.Add(_movesList);

        var rankingBox = new GroupBox
        {
            Text = " Ranking de lances ",
            ForeColor = Color.White,
            BackColor = SidebarBg,
            Font = new Font("Segoe UI", 10),
            Dock = DockStyle.Top,
            Height = 156,
            Padding = new Padding(10, 10, 10, 6)
        };
        var rankingLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2
        };
        rankingLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        rankingLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        rankingLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20f));
        rankingLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var whiteTitle = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Brancas",
            ForeColor = Color.FromArgb(220, 220, 220),
            Font = new Font("Segoe UI", 9, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter
        };
        var blackTitle = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Pretas",
            ForeColor = Color.FromArgb(220, 220, 220),
            Font = new Font("Segoe UI", 9, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter
        };

        _rankingWhiteLabel.Dock = DockStyle.Fill;
        _rankingWhiteLabel.Font = new Font("Consolas", 8.8f);
        _rankingWhiteLabel.ForeColor = Color.FromArgb(220, 220, 220);
        _rankingWhiteLabel.TextAlign = ContentAlignment.TopLeft;

        _rankingBlackLabel.Dock = DockStyle.Fill;
        _rankingBlackLabel.Font = new Font("Consolas", 8.8f);
        _rankingBlackLabel.ForeColor = Color.FromArgb(220, 220, 220);
        _rankingBlackLabel.TextAlign = ContentAlignment.TopLeft;

        rankingLayout.Controls.Add(whiteTitle, 0, 0);
        rankingLayout.Controls.Add(blackTitle, 1, 0);
        rankingLayout.Controls.Add(_rankingWhiteLabel, 0, 1);
        rankingLayout.Controls.Add(_rankingBlackLabel, 1, 1);
        rankingBox.Controls.Add(rankingLayout);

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
        _undoButton.Height = 38;
        _undoButton.FlatStyle = FlatStyle.Flat;
        _undoButton.BackColor = Color.FromArgb(99, 110, 114);
        _undoButton.ForeColor = Color.White;
        _undoButton.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        _undoButton.FlatAppearance.BorderSize = 0;
        _undoButton.Cursor = Cursors.Hand;
        _undoButton.Enabled = false;

        var legendLabel = new Label
        {
            Dock = DockStyle.Top,
            Height = 26,
            Text = "!! Brilh.  ★ Melhor  ! Exc.  · Bom  ? Imp.  ?? Erro  ??? Cap.",
            ForeColor = Color.FromArgb(210, 210, 210),
            Font = new Font("Segoe UI", 8.5f),
            TextAlign = ContentAlignment.MiddleLeft
        };

        side.Controls.Add(movesBox);
        side.Controls.Add(legendLabel);
        side.Controls.Add(rankingBox);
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
        _engineMoveCts?.Cancel();
        _position = Position.CreateInitial();
        _selectedSquare = -1;
        _bestMoveHint = null;
        _bestMoveHintScore = 0;
        _bestMoveHintKey = 0;
        _hasBestHint = false;
        _whiteStats = default;
        _blackStats = default;
        _history.Clear();
        _movesList.Items.Clear();
        _undoButton.Enabled = false;
        _statusLabel.Text = "Clique numa peça e depois na casa de destino.";
        UpdateAccuracyLabel();
        UpdateRankingPanel();
        Render();
        RefreshHint();
        ScheduleEngineMoveIfNeeded();
    }

    private void UndoLastMove()
    {
        if (_history.Count == 0) return;

        var entry = _history.Pop();
        _position = entry.Position;
        _whiteStats = entry.WhiteStats;
        _blackStats = entry.BlackStats;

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
        UpdateRankingPanel();
        Render();
        RefreshHint();
        ScheduleEngineMoveIfNeeded();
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

        if (_engineVsHumanCheck.Checked && IsPlayerSideToMove(_position))
        {
            _statusLabel.Text = "Aguarde a jogada da máquina no seu lado.";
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
            if (TryResolveCastleByRookClick(_selectedSquare, clicked, legalMoves, out var castleMove))
            {
                PlayMove(castleMove, _position);
                _selectedSquare = -1;
                Render();
                RefreshHint();
                return;
            }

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
        ScheduleEngineMoveIfNeeded();
    }

    private bool TryResolveCastleByRookClick(
        int selectedSquare,
        int clickedSquare,
        List<ChessMove> legalMoves,
        out ChessMove castleMove)
    {
        castleMove = default;

        var selectedPiece = PieceAt(selectedSquare);
        if (char.ToLowerInvariant(selectedPiece) != 'k') return false;
        if (IsWhitePiece(selectedPiece) != _position.WhiteToMove) return false;

        var clickedPiece = PieceAt(clickedSquare);
        if (char.ToLowerInvariant(clickedPiece) != 'r') return false;
        if (IsWhitePiece(clickedPiece) != _position.WhiteToMove) return false;

        var kingRow = selectedSquare / 8;
        var kingCol = selectedSquare % 8;
        var rookRow = clickedSquare / 8;
        var rookCol = clickedSquare % 8;
        if (kingRow != rookRow) return false;
        if (rookCol == kingCol) return false;

        var castleToCol = rookCol > kingCol ? 6 : 2;
        var castleToSquare = kingRow * 8 + castleToCol;
        var candidate = legalMoves.FirstOrDefault(m =>
            m.From == selectedSquare &&
            m.To == castleToSquare &&
            Math.Abs((m.To % 8) - (m.From % 8)) == 2);

        if (candidate.IsEmpty) return false;
        castleMove = candidate;
        return true;
    }

    private static int MaterialForSide(Position pos, bool whiteSide)
    {
        var score = 0;
        for (var r = 0; r < 8; r++)
        for (var c = 0; c < 8; c++)
        {
            var p = pos.Board[r, c];
            if (p == '.') continue;
            if (char.IsUpper(p) != whiteSide) continue;
            score += char.ToLowerInvariant(p) switch
            {
                'p' => 100, 'n' => 320, 'b' => 330, 'r' => 500, 'q' => 900, 'k' => 0, _ => 0
            };
        }
        return score;
    }

    private static (string symbol, string name) GetMoveQuality(
        int bestScore,
        int userScore,
        ChessMove move,
        ChessMove bestMove,
        Position posBefore)
    {
        var loss = Math.Max(0, bestScore - userScore);

        // "Brilhante" apenas para sacrifício real com avaliação próxima do melhor.
        var side = posBefore.WhiteToMove;
        var beforeMaterial = MaterialForSide(posBefore, side);
        var afterMaterial = MaterialForSide(posBefore.MakeMove(move), side);
        var isSacrifice = afterMaterial <= beforeMaterial - 100;

        if (isSacrifice && loss <= 35) return ("!!", "Brilhante");
        if (move.Equals(bestMove) || loss <= 15) return ("★", "Melhor");
        if (loss <= 60) return ("!", "Excelente");
        if (loss <= 140) return ("·", "Bom");
        if (loss <= 260) return ("?", "Imprecisão");
        if (loss <= 500) return ("??", "Erro");
        return ("???", "Capivarada");
    }

    private void PlayMove(ChessMove move, Position posBefore)
    {
        var repetition = BuildRepetitionMap();
        var preferFastMateForCurrentSide = _mateInFewMovesCheck.Checked && IsPlayerSideToMove(posBefore);
        _history.Push(new HistoryEntry(
            posBefore,
            _whiteStats,
            _blackStats));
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
            TryGetBestMove(
                posBefore,
                EvalTimeMs,
                repetition,
                out bestMove,
                out bestScore);
        }

        var userScore = move.Equals(bestMove)
            ? bestScore
            : Engine.EvaluateMove(
                posBefore,
                move,
                MaxSearchDepth,
                EvalTimeMs,
                repetition,
                RepetitionPenalty,
                preferFastMateForCurrentSide);
        var (symbol, qualityName) = GetMoveQuality(bestScore, userScore, move, bestMove, posBefore);

        if (posBefore.WhiteToMove) _whiteStats = _whiteStats.Add(symbol);
        else _blackStats = _blackStats.Add(symbol);
        Engine.LearnFromMove(posBefore, move, symbol);
        Engine.SaveLearning();

        _position = posBefore.MakeMove(move);
        var side = _position.WhiteToMove ? "Pretas" : "Brancas";
        var moveText = $"{(_movesList.Items.Count + 1).ToString(CultureInfo.InvariantCulture).PadLeft(2)}. {side}  {move.ToExplicitString()}  {symbol}";
        _movesList.Items.Add(moveText);
        _movesList.TopIndex = _movesList.Items.Count - 1;
        var status = $"Jogada: {move.ToExplicitString()}  {symbol} ({qualityName})";
        if (Engine.TryDescribeMateScore(userScore, out var mateInfo))
            status += $" | {mateInfo}";
        else if (preferFastMateForCurrentSide)
        {
            if (Engine.TryDescribeMateScore(bestScore, out var bestMate))
                status += $" | Mate encontrado: {bestMate}";
            else
                status += " | Sem mate forçado no horizonte atual";
        }
        _statusLabel.Text = status;
        UpdateAccuracyLabel();
        UpdateRankingPanel();
    }

    private void UpdateAccuracyLabel()
    {
        var total = _whiteStats.Total + _blackStats.Total;
        var weighted = _whiteStats.AccuracyPercent * _whiteStats.Total + _blackStats.AccuracyPercent * _blackStats.Total;
        var overall = total > 0 ? (int)Math.Round((double)weighted / total) : 0;
        _accuracyLabel.Text = $"Precisão geral: {overall}%  |  Br: {_whiteStats.AccuracyPercent}%  Pr: {_blackStats.AccuracyPercent}%";
    }

    private void UpdateRankingPanel()
    {
        _rankingWhiteLabel.Text =
            $"!!  {_whiteStats.Brilliant}\n" +
            $"★   {_whiteStats.Best}\n" +
            $"!   {_whiteStats.Excellent}\n" +
            $"·   {_whiteStats.Good}\n" +
            $"?   {_whiteStats.Inaccuracies}\n" +
            $"??  {_whiteStats.Mistakes}\n" +
            $"??? {_whiteStats.Blunders}";

        _rankingBlackLabel.Text =
            $"!!  {_blackStats.Brilliant}\n" +
            $"★   {_blackStats.Best}\n" +
            $"!   {_blackStats.Excellent}\n" +
            $"·   {_blackStats.Good}\n" +
            $"?   {_blackStats.Inaccuracies}\n" +
            $"??  {_blackStats.Mistakes}\n" +
            $"??? {_blackStats.Blunders}";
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
            TryGetBestMove(
                snapshot,
                HintTimeMs,
                repetition,
                out var best,
                out var bestScore);
            if (best.IsEmpty || cts.Token.IsCancellationRequested) return;
            BeginInvoke(() =>
            {
                if (cts.Token.IsCancellationRequested) return;
                _bestMoveHint = best;
                _bestMoveHintScore = bestScore;
                _bestMoveHintKey = snapshotKey;
                _hasBestHint = true;
                var mateSuffix = "";
                if (_mateInFewMovesCheck.Checked && IsPlayerSideToMove(snapshot))
                {
                    mateSuffix = Engine.TryDescribeMateScore(bestScore, out var mateInfo)
                        ? $" (Mate encontrado: {mateInfo})"
                        : " (Sem mate forçado no horizonte atual)";
                }
                else if (Engine.TryDescribeMateScore(bestScore, out var mateInfo))
                {
                    mateSuffix = $" ({mateInfo})";
                }

                _hintLabel.Text = $"Melhor lance: {best.ToExplicitString()}{mateSuffix}";
                Render();
            });
        }, cts.Token);
    }

    private void TryGetBestMove(
        Position position,
        int thinkTimeMs,
        Dictionary<ulong, int> repetition,
        out ChessMove bestMove,
        out int bestScore)
    {
        var applyForCurrentSide = IsPlayerSideToMove(position);
        var useProEngine = _proEngineCheck.Checked && applyForCurrentSide;
        var preferFastMate = _mateInFewMovesCheck.Checked && applyForCurrentSide;

        if (useProEngine &&
            UciEngineService.TryFindBestMove(position, thinkTimeMs, out var proMove, out var proScore))
        {
            bestMove = proMove;
            bestScore = proScore;
            return;
        }

        (bestMove, bestScore) = Engine.FindBestMoveAndScore(
            position,
            MaxSearchDepth,
            thinkTimeMs,
            repetition,
            RepetitionPenalty,
            preferFastMate);
    }

    private void OnEngineVsHumanToggled()
    {
        _engineMoveCts?.Cancel();
        if (_engineVsHumanCheck.Checked)
        {
            _statusLabel.Text = "Modo máquina vs humano ativado: a máquina joga do seu lado do tabuleiro.";
            ScheduleEngineMoveIfNeeded();
        }
        else
        {
            _statusLabel.Text = "Modo máquina vs humano desativado: ambos os lados são jogados manualmente.";
        }
    }

    private void ScheduleEngineMoveIfNeeded()
    {
        _engineMoveCts?.Cancel();

        if (!_engineVsHumanCheck.Checked)
            return;

        var legalMoves = _position.GenerateLegalMoves();
        if (legalMoves.Count == 0)
        {
            UpdateGameEndStatus();
            return;
        }

        // A máquina sempre joga do "seu lado" do tabuleiro,
        // que é o lado definido por PlayerSideIsWhite.
        if (!IsPlayerSideToMove(_position))
            return;

        _engineMoveCts = new CancellationTokenSource();
        var cts = _engineMoveCts;
        var snapshot = _position;
        var repetition = BuildRepetitionMap();

        _statusLabel.Text = "Máquina pensando no seu lado...";

        _ = Task.Run(() =>
        {
            TryGetBestMove(
                snapshot,
                EvalTimeMs + 800,
                repetition,
                out var best,
                out _);

            if (best.IsEmpty || cts.Token.IsCancellationRequested)
                return;

            BeginInvoke(() =>
            {
                if (cts.Token.IsCancellationRequested)
                    return;

                // Garante que ainda seja a vez da máquina nesse lado.
                if (!_engineVsHumanCheck.Checked || !IsPlayerSideToMove(_position))
                    return;

                PlayMove(best, _position);
                _selectedSquare = -1;
                Render();
                RefreshHint();

                // Após a jogada da máquina, agenda novamente caso ainda seja o lado dela
                // (por exemplo, em posições onde a jogada leva a promoção, etc.).
                ScheduleEngineMoveIfNeeded();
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
    public bool IsEmpty => From < 0 || To < 0 || From == To;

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

    public static bool TryParseForPosition(string input, Position position, out ChessMove move)
    {
        move = new ChessMove(-1, -1);
        if (string.IsNullOrWhiteSpace(input)) return false;

        var token = NormalizeMoveToken(input);
        if (token.Equals("O-O", StringComparison.OrdinalIgnoreCase) || token.Equals("0-0", StringComparison.OrdinalIgnoreCase))
            return TryBuildCastleMove(position, kingSide: true, out move);

        if (token.Equals("O-O-O", StringComparison.OrdinalIgnoreCase) || token.Equals("0-0-0", StringComparison.OrdinalIgnoreCase))
            return TryBuildCastleMove(position, kingSide: false, out move);

        return TryParse(token, out move);
    }

    private static bool TryBuildCastleMove(Position position, bool kingSide, out ChessMove move)
    {
        var rank = position.WhiteToMove ? 7 : 0;
        var from = rank * 8 + 4;
        var to = rank * 8 + (kingSide ? 6 : 2);
        var target = new ChessMove(from, to);
        move = position.GenerateLegalMoves().FirstOrDefault(m => m.Equals(target));
        return !move.IsEmpty;
    }

    private static string NormalizeMoveToken(string input)
    {
        var token = input.Trim();
        while (token.Length > 0 && "+#!?".Contains(token[^1], StringComparison.Ordinal))
            token = token[..^1];
        return token;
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
    public bool WhiteCanCastleKingSide { get; }
    public bool WhiteCanCastleQueenSide { get; }
    public bool BlackCanCastleKingSide { get; }
    public bool BlackCanCastleQueenSide { get; }

    private Position(
        char[,] board,
        bool whiteToMove,
        bool whiteCanCastleKingSide,
        bool whiteCanCastleQueenSide,
        bool blackCanCastleKingSide,
        bool blackCanCastleQueenSide)
    {
        Board = board;
        WhiteToMove = whiteToMove;
        WhiteCanCastleKingSide = whiteCanCastleKingSide;
        WhiteCanCastleQueenSide = whiteCanCastleQueenSide;
        BlackCanCastleKingSide = blackCanCastleKingSide;
        BlackCanCastleQueenSide = blackCanCastleQueenSide;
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
        return new Position(
            b,
            true,
            whiteCanCastleKingSide: true,
            whiteCanCastleQueenSide: true,
            blackCanCastleKingSide: true,
            blackCanCastleQueenSide: true);
    }

    public Position MakeMove(ChessMove m)
    {
        var clone = (char[,])Board.Clone();
        var fr = m.From / 8; var fc = m.From % 8;
        var tr = m.To / 8; var tc = m.To % 8;
        var piece = clone[fr, fc];
        var captured = clone[tr, tc];

        var whiteCanCastleKingSide = WhiteCanCastleKingSide;
        var whiteCanCastleQueenSide = WhiteCanCastleQueenSide;
        var blackCanCastleKingSide = BlackCanCastleKingSide;
        var blackCanCastleQueenSide = BlackCanCastleQueenSide;

        if (piece == 'K')
        {
            whiteCanCastleKingSide = false;
            whiteCanCastleQueenSide = false;
        }
        else if (piece == 'k')
        {
            blackCanCastleKingSide = false;
            blackCanCastleQueenSide = false;
        }
        else if (piece == 'R')
        {
            if (fr == 7 && fc == 0) whiteCanCastleQueenSide = false;
            else if (fr == 7 && fc == 7) whiteCanCastleKingSide = false;
        }
        else if (piece == 'r')
        {
            if (fr == 0 && fc == 0) blackCanCastleQueenSide = false;
            else if (fr == 0 && fc == 7) blackCanCastleKingSide = false;
        }

        if (captured == 'R')
        {
            if (tr == 7 && tc == 0) whiteCanCastleQueenSide = false;
            else if (tr == 7 && tc == 7) whiteCanCastleKingSide = false;
        }
        else if (captured == 'r')
        {
            if (tr == 0 && tc == 0) blackCanCastleQueenSide = false;
            else if (tr == 0 && tc == 7) blackCanCastleKingSide = false;
        }

        clone[fr, fc] = '.';

        if ((piece == 'K' || piece == 'k') && Math.Abs(tc - fc) == 2)
        {
            var rookFromCol = tc > fc ? 7 : 0;
            var rookToCol = tc > fc ? 5 : 3;
            var rook = clone[fr, rookFromCol];
            clone[fr, rookFromCol] = '.';
            clone[fr, rookToCol] = rook;
        }

        if ((piece == 'P' && tr == 0) || (piece == 'p' && tr == 7))
        {
            var promo = m.Promotion == '\0' ? 'Q' : m.Promotion;
            piece = char.IsUpper(piece) ? char.ToUpperInvariant(promo) : char.ToLowerInvariant(promo);
        }

        clone[tr, tc] = piece;
        return new Position(
            clone,
            !WhiteToMove,
            whiteCanCastleKingSide,
            whiteCanCastleQueenSide,
            blackCanCastleKingSide,
            blackCanCastleQueenSide);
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

            if (!attacksOnly)
            {
                if (isWhite && r == 7 && c == 4)
                {
                    if (WhiteCanCastleKingSide &&
                        Board[7, 5] == '.' &&
                        Board[7, 6] == '.' &&
                        Board[7, 7] == 'R' &&
                        !IsSquareAttacked(7, 4, byWhite: false) &&
                        !IsSquareAttacked(7, 5, byWhite: false) &&
                        !IsSquareAttacked(7, 6, byWhite: false))
                    {
                        moves.Add(new ChessMove(7 * 8 + 4, 7 * 8 + 6));
                    }

                    if (WhiteCanCastleQueenSide &&
                        Board[7, 1] == '.' &&
                        Board[7, 2] == '.' &&
                        Board[7, 3] == '.' &&
                        Board[7, 0] == 'R' &&
                        !IsSquareAttacked(7, 4, byWhite: false) &&
                        !IsSquareAttacked(7, 3, byWhite: false) &&
                        !IsSquareAttacked(7, 2, byWhite: false))
                    {
                        moves.Add(new ChessMove(7 * 8 + 4, 7 * 8 + 2));
                    }
                }
                else if (!isWhite && r == 0 && c == 4)
                {
                    if (BlackCanCastleKingSide &&
                        Board[0, 5] == '.' &&
                        Board[0, 6] == '.' &&
                        Board[0, 7] == 'r' &&
                        !IsSquareAttacked(0, 4, byWhite: true) &&
                        !IsSquareAttacked(0, 5, byWhite: true) &&
                        !IsSquareAttacked(0, 6, byWhite: true))
                    {
                        moves.Add(new ChessMove(0 * 8 + 4, 0 * 8 + 6));
                    }

                    if (BlackCanCastleQueenSide &&
                        Board[0, 1] == '.' &&
                        Board[0, 2] == '.' &&
                        Board[0, 3] == '.' &&
                        Board[0, 0] == 'r' &&
                        !IsSquareAttacked(0, 4, byWhite: true) &&
                        !IsSquareAttacked(0, 3, byWhite: true) &&
                        !IsSquareAttacked(0, 2, byWhite: true))
                    {
                        moves.Add(new ChessMove(0 * 8 + 4, 0 * 8 + 2));
                    }
                }
            }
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
    private enum TTFlag { Exact, LowerBound, UpperBound }
    private readonly record struct TTEntry(int Depth, int Score, TTFlag Flag, ChessMove BestMove);

    private sealed class SearchContext
    {
        public Stopwatch Stopwatch { get; init; } = Stopwatch.StartNew();
        public int TimeLimitMs { get; init; }
        public int RepetitionPenalty { get; init; }
        public bool PreferFastMate { get; init; }
        public Dictionary<ulong, int> Repetition { get; init; } = new();
        public Dictionary<ulong, TTEntry> TT { get; init; } = new(1 << 15);
        public ChessMove?[,] Killers { get; init; } = new ChessMove?[64, 2];
        public int[,,] History { get; init; } = new int[2, 64, 64];
        public int NodeCounter;
    }

    private sealed class OpeningEntry
    {
        public List<string> PositionMoves { get; set; } = new();
        public List<string> BookMoves { get; set; } = new();
    }

    private sealed class LearnedEntry
    {
        public ulong PositionKey { get; set; }
        public string Move { get; set; } = "";
        public int Weight { get; set; }
    }

    private const int INF = 1_000_000;
    private const int MateScore = 900_000;
    private const int MateScoreWindow = 2048;
    private const int AspirationWindow = 55;
    private static readonly Dictionary<ulong, Dictionary<ChessMove, int>> LearnedMoveWeights = new();
    private static readonly Dictionary<ulong, List<ChessMove>> OpeningBook = new();
    private static readonly string LearningDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChessTrainer");
    private static readonly string LearningFile = Path.Combine(LearningDir, "learning.json");
    private static readonly string OpeningBookFileAppDir = Path.Combine(AppContext.BaseDirectory, "opening-book.json");
    private static readonly string OpeningBookFileCwd = Path.Combine(Environment.CurrentDirectory, "opening-book.json");
    private static bool LearningLoaded;
    private static bool OpeningLoaded;

    public static ChessMove FindBestMove(Position pos, int depth)
    {
        var (move, _) = FindBestMoveAndScore(pos, Math.Max(1, depth), 250, null, 16);
        return move;
    }

    public static bool TryDescribeMateScore(int score, out string description)
    {
        description = "";
        if (!TryGetMateDistanceInPlies(score, out var plies)) return false;

        var lances = Math.Max(1, (plies + 1) / 2);
        description = score > 0 ? $"Mate em {lances}" : $"Sofre mate em {lances}";
        return true;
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
            if (pos.WhiteCanCastleKingSide) { hash ^= 2UL; hash *= 1099511628211UL; }
            if (pos.WhiteCanCastleQueenSide) { hash ^= 4UL; hash *= 1099511628211UL; }
            if (pos.BlackCanCastleKingSide) { hash ^= 8UL; hash *= 1099511628211UL; }
            if (pos.BlackCanCastleQueenSide) { hash ^= 16UL; hash *= 1099511628211UL; }
            return hash;
        }
    }

        public static (ChessMove move, int score) FindBestMoveAndScore(
        Position pos,
        int maxDepth,
        int timeLimitMs,
        Dictionary<ulong, int>? repetitionMap,
        int repetitionPenalty,
        bool preferFastMate = false)
    {
        LoadOpeningBook();
        var legalMoves = pos.GenerateLegalMoves();
        if (legalMoves.Count == 0) return (new ChessMove(-1, -1), 0);

        if (TablebaseService.TryProbe(pos, out var tablebaseMove, out var tablebaseScore))
            return (tablebaseMove, tablebaseScore);

        if (!preferFastMate && TryGetBookMove(pos, legalMoves, out var bookMove))
            return (bookMove, 20);

        // Quando o modo "Mate em poucas jogadas" está ativo, usamos
        // uma busca significativamente mais profunda e com mais tempo,
        // mesmo que isso deixe o motor mais pesado.
        var targetDepth = Math.Max(1, maxDepth + (preferFastMate ? 4 : 0));
        var targetTime = Math.Max(120, timeLimitMs + (preferFastMate ? 1000 : 0));

        var ctx = new SearchContext
        {
            TimeLimitMs = targetTime,
            RepetitionPenalty = repetitionPenalty,
            PreferFastMate = preferFastMate,
            Repetition = repetitionMap is null ? new Dictionary<ulong, int>() : new Dictionary<ulong, int>(repetitionMap)
        };

        var bestMove = legalMoves[0];
        var bestScore = -INF;

        for (var depth = 1; depth <= targetDepth; depth++)
        {
            try
            {
                var alpha = -INF;
                var beta = INF;
                if (depth >= 3 && bestScore > -INF / 2)
                {
                    alpha = Math.Max(-INF, bestScore - AspirationWindow);
                    beta = Math.Min(INF, bestScore + AspirationWindow);
                }

                ChessMove iterMove;
                int iterScore;
                while (true)
                {
                    (iterMove, iterScore) = SearchRoot(pos, legalMoves, depth, ctx, alpha, beta);
                    if (iterScore <= alpha && alpha > -INF)
                    {
                        alpha = Math.Max(-INF, alpha - AspirationWindow * 2);
                        beta = Math.Min(INF, beta + AspirationWindow);
                        continue;
                    }

                    if (iterScore >= beta && beta < INF)
                    {
                        alpha = Math.Max(-INF, alpha - AspirationWindow);
                        beta = Math.Min(INF, beta + AspirationWindow * 2);
                        continue;
                    }

                    break;
                }

                if (!iterMove.IsEmpty)
                {
                    if (IsBetterScore(iterScore, bestScore, preferFastMate))
                    {
                        bestMove = iterMove;
                        bestScore = iterScore;
                    }
                }
            }
            catch (TimeoutException)
            {
                break;
            }

            if (ctx.Stopwatch.ElapsedMilliseconds >= ctx.TimeLimitMs)
                break;
        }

        return (bestMove, bestScore);
    }

    private static (ChessMove move, int score) SearchRoot(
        Position pos,
        List<ChessMove> rootMoves,
        int depth,
        SearchContext ctx,
        int alpha,
        int beta)
    {
        var bestScore = -INF;
        var bestMove = rootMoves[0];

        var key = PositionKey(pos);
        ctx.TT.TryGetValue(key, out var ttEntry);
        var ordered = new List<ChessMove>(rootMoves);
        OrderMoves(pos, ordered, 0, ttEntry.BestMove, ctx, tacticalOnly: false);

        foreach (var move in ordered)
        {
            CheckTimeout(ctx);
            var child = pos.MakeMove(move);
            var score = -Negamax(child, depth - 1, -beta, -alpha, 1, ctx);
            if (IsBetterScore(score, bestScore, ctx.PreferFastMate))
            {
                bestScore = score;
                bestMove = move;
            }
            if (score > alpha) alpha = score;
        }

        ctx.TT[key] = new TTEntry(depth, bestScore, TTFlag.Exact, bestMove);
        return (bestMove, bestScore);
    }

        public static int EvaluateMove(
        Position pos,
        ChessMove move,
        int maxDepth,
        int timeLimitMs,
        Dictionary<ulong, int>? repetitionMap,
        int repetitionPenalty,
        bool preferFastMate = false)
    {
        var next = pos.MakeMove(move);
        // Segue a mesma lógica de deixar a busca mais pesada
        // quando o usuário marca "Mate em poucas jogadas".
        var targetDepth = Math.Max(1, maxDepth + (preferFastMate ? 4 : 0));
        var targetTime = Math.Max(120, timeLimitMs + (preferFastMate ? 1000 : 0));
        var ctx = new SearchContext
        {
            TimeLimitMs = targetTime,
            RepetitionPenalty = repetitionPenalty,
            PreferFastMate = preferFastMate,
            Repetition = repetitionMap is null ? new Dictionary<ulong, int>() : new Dictionary<ulong, int>(repetitionMap)
        };

        try
        {
            return -Negamax(next, Math.Max(0, targetDepth - 1), -INF, INF, 1, ctx);
        }
        catch (TimeoutException)
        {
            return -EvaluatePerspective(next);
        }
    }

    public static void LearnFromMove(Position pos, ChessMove move, string qualitySymbol)
    {
        LoadOpeningBook();

        var delta = qualitySymbol switch
        {
            "!!" => 4,
            "★" => 3,
            "!" => 2,
            "·" => 1,
            "?" => 0,
            "??" => -2,
            "???" => -3,
            _ => 0
        };

        var key = PositionKey(pos);
        if (OpeningBook.TryGetValue(key, out var bookMoves) && bookMoves.Contains(move))
            delta += delta >= 0 ? 2 : 1;

        if (delta == 0) return;

        if (!LearnedMoveWeights.TryGetValue(key, out var map))
        {
            map = new Dictionary<ChessMove, int>();
            LearnedMoveWeights[key] = map;
        }

        map.TryGetValue(move, out var current);
        var updated = Math.Clamp(current + delta, -20, 20);
        map[move] = updated;
    }

    public static void LoadLearning()
    {
        if (LearningLoaded) return;
        LearningLoaded = true;
        try
        {
            if (!File.Exists(LearningFile)) return;
            var json = File.ReadAllText(LearningFile);
            var entries = JsonSerializer.Deserialize<List<LearnedEntry>>(json);
            if (entries is null) return;

            foreach (var e in entries)
            {
                if (!ChessMove.TryParse(e.Move, out var move)) continue;
                if (!LearnedMoveWeights.TryGetValue(e.PositionKey, out var map))
                {
                    map = new Dictionary<ChessMove, int>();
                    LearnedMoveWeights[e.PositionKey] = map;
                }
                map[move] = Math.Clamp(e.Weight, -20, 20);
            }
        }
        catch
        {
            // Ignora corrupção de arquivo sem quebrar o app.
        }
    }

    private static void LoadOpeningBook()
    {
        if (OpeningLoaded) return;
        OpeningLoaded = true;
        OpeningBook.Clear();

        // Livro padrão mínimo para iniciar bem as primeiras jogadas.
        AddBookLine(Array.Empty<string>(), new[] { "e2e4", "d2d4", "g1f3", "c2c4" });
        AddBookLine(new[] { "e2e4" }, new[] { "e7e5", "c7c5", "e7e6", "c7c6" });
        AddBookLine(new[] { "d2d4" }, new[] { "d7d5", "g8f6", "e7e6" });
        AddBookLine(new[] { "c2c4" }, new[] { "e7e5", "g8f6", "e7e6" });
        AddBookLine(new[] { "g1f3" }, new[] { "d7d5", "g8f6", "c7c5" });
        AddBookLine(new[] { "e2e4", "e7e5" }, new[] { "g1f3", "f1c4", "d2d4" });
        AddBookLine(new[] { "e2e4", "c7c5" }, new[] { "g1f3", "c2c3", "d2d4" });
        AddBookLine(new[] { "d2d4", "d7d5" }, new[] { "c2c4", "g1f3", "e2e3" });

        try
        {
            var file = File.Exists(OpeningBookFileAppDir)
                ? OpeningBookFileAppDir
                : (File.Exists(OpeningBookFileCwd) ? OpeningBookFileCwd : null);
            if (file is null) return;

            var json = File.ReadAllText(file);
            var entries = JsonSerializer.Deserialize<List<OpeningEntry>>(json);
            if (entries is null) return;

            foreach (var e in entries)
                AddBookLine(e.PositionMoves, e.BookMoves);
        }
        catch
        {
            // Falha no book externo não deve quebrar o app.
        }
    }

    private static void AddBookLine(IEnumerable<string> positionMoves, IEnumerable<string> bookMoves)
    {
        var pos = Position.CreateInitial();
        foreach (var moveStr in positionMoves)
        {
            if (!ChessMove.TryParseForPosition(moveStr, pos, out var move)) return;
            var legal = pos.GenerateLegalMoves();
            if (!legal.Contains(move)) return;
            pos = pos.MakeMove(move);
        }

        var legalMoves = pos.GenerateLegalMoves();
        var accepted = new List<ChessMove>();
        foreach (var bm in bookMoves)
        {
            if (!ChessMove.TryParseForPosition(bm, pos, out var move)) continue;
            if (legalMoves.Contains(move)) accepted.Add(move);
        }
        if (accepted.Count == 0) return;

        var key = PositionKey(pos);
        if (!OpeningBook.TryGetValue(key, out var list))
        {
            list = new List<ChessMove>();
            OpeningBook[key] = list;
        }
        foreach (var m in accepted)
            if (!list.Contains(m)) list.Add(m);
    }

    private static bool TryGetBookMove(Position pos, List<ChessMove> legalMoves, out ChessMove move)
    {
        var key = PositionKey(pos);
        if (!OpeningBook.TryGetValue(key, out var bookMoves) || bookMoves.Count == 0)
        {
            move = default;
            return false;
        }

        move = bookMoves
            .Where(legalMoves.Contains)
            .OrderByDescending(m =>
            {
                if (!LearnedMoveWeights.TryGetValue(key, out var map)) return 0;
                return map.TryGetValue(m, out var bias) ? bias : 0;
            })
            .FirstOrDefault();

        return !move.IsEmpty;
    }

    public static void SaveLearning()
    {
        try
        {
            Directory.CreateDirectory(LearningDir);
            var entries = new List<LearnedEntry>(4096);
            foreach (var posPair in LearnedMoveWeights)
            foreach (var movePair in posPair.Value)
                entries.Add(new LearnedEntry
                {
                    PositionKey = posPair.Key,
                    Move = movePair.Key.ToString(),
                    Weight = movePair.Value
                });

            var json = JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = false });
            File.WriteAllText(LearningFile, json);
        }
        catch
        {
            // Falha de IO não deve interromper cálculo/partida.
        }
    }

    private static int Negamax(
        Position pos,
        int depth,
        int alpha,
        int beta,
        int ply,
        SearchContext ctx)
    {
        var posHash = PositionKey(pos);
        ctx.Repetition.TryGetValue(posHash, out var seen);
        if (seen >= 2) return -ctx.RepetitionPenalty; // Desestimula repetição que tende a empate.
        ctx.Repetition[posHash] = seen + 1;

        CheckTimeout(ctx);

        var inCheck = pos.IsInCheck(pos.WhiteToMove);
        if (inCheck && depth > 0 && depth < 12)
            depth++;

        if (depth <= 0)
        {
            var q = Quiescence(pos, alpha, beta, ply, ctx);
            ctx.Repetition[posHash] = seen;
            return q;
        }

        var key = posHash;
        var originalAlpha = alpha;
        ChessMove ttMove = default;
        if (ctx.TT.TryGetValue(key, out var cached) && cached.Depth >= depth)
        {
            ttMove = cached.BestMove;
            if (cached.Flag == TTFlag.Exact)
            {
                ctx.Repetition[posHash] = seen;
                return cached.Score;
            }
            if (cached.Flag == TTFlag.LowerBound) alpha = Math.Max(alpha, cached.Score);
            else if (cached.Flag == TTFlag.UpperBound) beta = Math.Min(beta, cached.Score);
            if (alpha >= beta)
            {
                ctx.Repetition[posHash] = seen;
                return cached.Score;
            }
        }

        var legalMoves = pos.GenerateLegalMoves();
        if (legalMoves.Count == 0)
        {
            ctx.Repetition[posHash] = seen;
            if (pos.IsInCheck(pos.WhiteToMove)) return -MateScore + ply;
            return 0;
        }

        OrderMoves(pos, legalMoves, ply, ttMove, ctx, tacticalOnly: false);
        var best = int.MinValue + 1;
        var bestMove = legalMoves[0];
        var sideIndex = pos.WhiteToMove ? 0 : 1;
        for (var i = 0; i < legalMoves.Count; i++)
        {
            var move = legalMoves[i];
            var child = pos.MakeMove(move);
            var allowLmr = depth >= 3 &&
                           i >= 4 &&
                           !inCheck &&
                           !IsCapture(pos, move) &&
                           move.Promotion == '\0';
            int score;
            if (allowLmr)
            {
                score = -Negamax(child, depth - 2, -alpha - 1, -alpha, ply + 1, ctx);
                if (score > alpha)
                    score = -Negamax(child, depth - 1, -beta, -alpha, ply + 1, ctx);
            }
            else
            {
                score = -Negamax(child, depth - 1, -beta, -alpha, ply + 1, ctx);
            }
            if (IsBetterScore(score, best, ctx.PreferFastMate))
            {
                best = score;
                bestMove = move;
            }
            if (best > alpha) alpha = best;
            if (alpha >= beta)
            {
                if (!IsCapture(pos, move))
                {
                    UpdateKillers(ctx, ply, move);
                    UpdateHistory(ctx, sideIndex, move, depth);
                }
                break;
            }
        }

        var flag = best <= originalAlpha ? TTFlag.UpperBound : (best >= beta ? TTFlag.LowerBound : TTFlag.Exact);
        ctx.TT[key] = new TTEntry(depth, best, flag, bestMove);
        ctx.Repetition[posHash] = seen;
        return best;
    }

    private static int Quiescence(Position pos, int alpha, int beta, int ply, SearchContext ctx)
    {
        CheckTimeout(ctx);

        var standPat = EvaluatePerspective(pos);
        if (standPat >= beta) return beta;
        if (standPat > alpha) alpha = standPat;

        var tacticalMoves = pos.GenerateLegalMoves()
            .Where(m => IsTacticalMove(pos, m))
            .ToList();
        if (tacticalMoves.Count == 0) return alpha;

        OrderMoves(pos, tacticalMoves, ply, default, ctx, tacticalOnly: true);
        foreach (var move in tacticalMoves)
        {
            var child = pos.MakeMove(move);
            var score = -Quiescence(child, -beta, -alpha, ply + 1, ctx);
            if (score >= beta) return beta;
            if (score > alpha) alpha = score;
        }
        return alpha;
    }

    private static void OrderMoves(
        Position pos,
        List<ChessMove> moves,
        int ply,
        ChessMove ttMove,
        SearchContext ctx,
        bool tacticalOnly)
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
            if (!ttMove.IsEmpty && m.Equals(ttMove))
                score += 2_000_000;
            if (target != '.')
                score += 10_000 + PieceValue(target) - PieceValue(attacker) / 10;
            if (m.Promotion != '\0')
                score += 8_000;

            if (!tacticalOnly)
            {
                if (ctx.PreferFastMate && IsCheckingMove(pos, m))
                    score += 14_000;

                if (ply < ctx.Killers.GetLength(0))
                {
                    if (ctx.Killers[ply, 0].HasValue && m.Equals(ctx.Killers[ply, 0]!.Value)) score += 900_000;
                    else if (ctx.Killers[ply, 1].HasValue && m.Equals(ctx.Killers[ply, 1]!.Value)) score += 850_000;
                }

                var sideIdx = pos.WhiteToMove ? 0 : 1;
                score += ctx.History[sideIdx, m.From, m.To];
            }

            // Bônus por centralização para ajudar ordenação.
            score += 14 - (Math.Abs(3 - tr) + Math.Abs(3 - tc)) * 2;

            // Aprendizado adaptativo: prioriza padrões bons do usuário para a mesma posição.
            var key = PositionKey(pos);
            if (LearnedMoveWeights.TryGetValue(key, out var map) && map.TryGetValue(m, out var bias))
                score += bias * 30;

            return score;
        }

        moves.Sort((a, b) => Score(b).CompareTo(Score(a)));
    }

    private static bool IsCapture(Position pos, ChessMove move)
    {
        var tr = move.To / 8; var tc = move.To % 8;
        return pos.Board[tr, tc] != '.';
    }

    private static bool IsCheckingMove(Position pos, ChessMove move)
    {
        var child = pos.MakeMove(move);
        return child.IsInCheck(child.WhiteToMove);
    }

    private static bool IsTacticalMove(Position pos, ChessMove move) =>
        IsCapture(pos, move) || move.Promotion != '\0';

    private static bool TryGetMateDistanceInPlies(int score, out int plies)
    {
        plies = 0;
        var abs = Math.Abs(score);
        if (abs < MateScore - MateScoreWindow || abs > MateScore) return false;
        plies = MateScore - abs;
        return plies >= 0;
    }

    private static bool IsBetterScore(int candidate, int currentBest, bool preferFastMate)
    {
        if (candidate == currentBest) return false;
        if (!preferFastMate) return candidate > currentBest;

        var candMate = TryGetMateDistanceInPlies(candidate, out var candPlies);
        var bestMate = TryGetMateDistanceInPlies(currentBest, out var bestPlies);

        if (candidate > 0 && candMate)
        {
            if (!(currentBest > 0 && bestMate)) return true;
            if (candPlies != bestPlies) return candPlies < bestPlies;
        }

        if (candidate < 0 && candMate && currentBest < 0 && bestMate && candPlies != bestPlies)
            return candPlies > bestPlies;

        return candidate > currentBest;
    }

    private static void UpdateKillers(SearchContext ctx, int ply, ChessMove move)
    {
        if (ply >= ctx.Killers.GetLength(0)) return;
        if (ctx.Killers[ply, 0].HasValue && ctx.Killers[ply, 0]!.Value.Equals(move)) return;
        ctx.Killers[ply, 1] = ctx.Killers[ply, 0];
        ctx.Killers[ply, 0] = move;
    }

    private static void UpdateHistory(SearchContext ctx, int sideIdx, ChessMove move, int depth)
    {
        var bonus = depth * depth;
        var cur = ctx.History[sideIdx, move.From, move.To];
        ctx.History[sideIdx, move.From, move.To] = Math.Clamp(cur + bonus, 0, 200_000);
    }

    private static int EvaluatePerspective(Position pos)
    {
        var eval = Evaluate(pos);
        return pos.WhiteToMove ? eval : -eval;
    }

    private static void CheckTimeout(SearchContext ctx)
    {
        ctx.NodeCounter++;
        if ((ctx.NodeCounter & 1023) == 0 && ctx.Stopwatch.ElapsedMilliseconds >= ctx.TimeLimitMs)
            throw new TimeoutException();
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
        var whiteBishops = 0;
        var blackBishops = 0;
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
            if (p == 'B') whiteBishops++;
            else if (p == 'b') blackBishops++;
        }

        // Heurística de cerco do rei: reduzir casas seguras do rei adversário.
        var whiteKingSafe = pos.CountKingSafeMoves(true);
        var blackKingSafe = pos.CountKingSafeMoves(false);
        score += (whiteKingSafe - blackKingSafe) * 12;

        if (whiteBishops >= 2) score += 28;
        if (blackBishops >= 2) score -= 28;

        var whitePawnEval = EvaluatePawnStructure(pos, true);
        var blackPawnEval = EvaluatePawnStructure(pos, false);
        score += whitePawnEval - blackPawnEval;

        score += EvaluateKingExposure(pos, true) - EvaluateKingExposure(pos, false);
        score += EvaluateDevelopment(pos, true) - EvaluateDevelopment(pos, false);
        score += EvaluateMobility(pos, true) - EvaluateMobility(pos, false);

        return score;
    }

    private static int EvaluateMobility(Position pos, bool white)
    {
        var count = 0;
        var forward = white ? -1 : 1;

        bool IsOwn(char p) => p != '.' && char.IsUpper(p) == white;
        bool IsEnemy(char p) => p != '.' && char.IsUpper(p) != white;

        for (var r = 0; r < 8; r++)
        for (var c = 0; c < 8; c++)
        {
            var piece = pos.Board[r, c];
            if (!IsOwn(piece)) continue;
            var lower = char.ToLowerInvariant(piece);

            if (lower == 'n')
            {
                var jumps = new (int dr, int dc)[] { (-2, -1), (-2, 1), (-1, -2), (-1, 2), (1, -2), (1, 2), (2, -1), (2, 1) };
                foreach (var (dr, dc) in jumps)
                {
                    var tr = r + dr;
                    var tc = c + dc;
                    if (tr is < 0 or > 7 || tc is < 0 or > 7) continue;
                    var target = pos.Board[tr, tc];
                    if (target == '.' || IsEnemy(target)) count++;
                }
                continue;
            }

            if (lower == 'b' || lower == 'r' || lower == 'q')
            {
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
                        var target = pos.Board[tr, tc];
                        if (target == '.')
                        {
                            count++;
                        }
                        else
                        {
                            if (IsEnemy(target)) count++;
                            break;
                        }

                        tr += dr;
                        tc += dc;
                    }
                }
                continue;
            }

            if (lower == 'k')
            {
                for (var dr = -1; dr <= 1; dr++)
                for (var dc = -1; dc <= 1; dc++)
                {
                    if (dr == 0 && dc == 0) continue;
                    var tr = r + dr;
                    var tc = c + dc;
                    if (tr is < 0 or > 7 || tc is < 0 or > 7) continue;
                    var target = pos.Board[tr, tc];
                    if (target == '.' || IsEnemy(target)) count++;
                }
                continue;
            }

            if (lower == 'p')
            {
                var tr = r + forward;
                if (tr is >= 0 and <= 7)
                {
                    if (c > 0 && IsEnemy(pos.Board[tr, c - 1])) count++;
                    if (c < 7 && IsEnemy(pos.Board[tr, c + 1])) count++;
                }
            }
        }

        return count * 4;
    }

    private static int EvaluatePawnStructure(Position pos, bool white)
    {
        var pawnsByFile = new int[8];
        var pawns = new List<(int r, int c)>(8);
        var enemyPawn = white ? 'p' : 'P';
        var score = 0;

        for (var r = 0; r < 8; r++)
        for (var c = 0; c < 8; c++)
        {
            var p = pos.Board[r, c];
            if (p == (white ? 'P' : 'p'))
            {
                pawnsByFile[c]++;
                pawns.Add((r, c));
            }
        }

        for (var file = 0; file < 8; file++)
            if (pawnsByFile[file] > 1)
                score -= (pawnsByFile[file] - 1) * 14;

        foreach (var (r, c) in pawns)
        {
            var hasLeft = c > 0 && pawnsByFile[c - 1] > 0;
            var hasRight = c < 7 && pawnsByFile[c + 1] > 0;
            if (!hasLeft && !hasRight) score -= 11;

            var passed = true;
            var start = white ? r - 1 : r + 1;
            var end = white ? -1 : 8;
            var step = white ? -1 : 1;
            for (var rr = start; rr != end; rr += step)
            {
                for (var cc = Math.Max(0, c - 1); cc <= Math.Min(7, c + 1); cc++)
                {
                    if (pos.Board[rr, cc] == enemyPawn)
                    {
                        passed = false;
                        break;
                    }
                }

                if (!passed) break;
            }

            if (passed)
            {
                var advance = white ? (6 - r) : (r - 1);
                score += 12 + Math.Max(0, advance) * 6;
            }
        }

        return score;
    }

    private static int EvaluateKingExposure(Position pos, bool white)
    {
        var king = white ? 'K' : 'k';
        var kr = -1;
        var kc = -1;
        for (var r = 0; r < 8; r++)
        for (var c = 0; c < 8; c++)
        {
            if (pos.Board[r, c] == king)
            {
                kr = r;
                kc = c;
                break;
            }
        }

        if (kr < 0) return -120;

        var pawn = white ? 'P' : 'p';
        var dir = white ? -1 : 1;
        var shieldRow = kr + dir;
        var score = 0;
        if (shieldRow is >= 0 and <= 7)
        {
            for (var dc = -1; dc <= 1; dc++)
            {
                var col = kc + dc;
                if (col is < 0 or > 7) continue;
                if (pos.Board[shieldRow, col] != pawn)
                    score -= 10;
            }
        }

        return score;
    }

    private static int EvaluateDevelopment(Position pos, bool white)
    {
        var score = 0;
        if (white)
        {
            if (pos.Board[7, 1] != 'N') score += 8;
            if (pos.Board[7, 6] != 'N') score += 8;
            if (pos.Board[7, 2] != 'B') score += 8;
            if (pos.Board[7, 5] != 'B') score += 8;
            if (pos.Board[7, 3] != 'Q') score += 3;
        }
        else
        {
            if (pos.Board[0, 1] != 'n') score += 8;
            if (pos.Board[0, 6] != 'n') score += 8;
            if (pos.Board[0, 2] != 'b') score += 8;
            if (pos.Board[0, 5] != 'b') score += 8;
            if (pos.Board[0, 3] != 'q') score += 3;
        }

        return score;
    }
}
