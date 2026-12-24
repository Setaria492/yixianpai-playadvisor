using System;
namespace YxDraw;

internal readonly record struct Box(int L, int T, int R, int B)
{
    public int Width => R - L;
    public int Height => B - T;
    public bool Contains(int x, int y) => x >= L && x < R && y >= T && y < B;
}

internal readonly record struct DrawerInput(
    long NowMs,
    bool Standalone,
    Box Bounds,
    Box Work,
    Box Game,
    double Scale,
    bool DockLeft,
    int CursorX,
    int CursorY,
    bool MouseDown,
    bool Pinned,
    bool InputLocked);

internal readonly record struct DrawerFrame(
    bool DrawerMode,
    bool PanelVisible,
    bool TabVisible,
    bool Animating,
    bool Expanded,
    int PanelX,
    int PanelY,
    int PanelWidth,
    int PanelHeight,
    int ClipL,
    int ClipR,
    Box TabBox);

/// <summary>
/// Pure layout and state machine for windowed side-docking vs fullscreen/large-window edge-drawer auto-hide.
/// In windowed mode (when either side of the game window fits the overlay), keeps the overlay docked beside the game.
/// When the game fills the monitor (fullscreen / maximized / windowed-fullscreen / no side room), collapses the overlay
/// into a crisp ink-gold bookmark tab on the active edge and smoothly slides it out on hover or click.
/// </summary>
internal sealed class EdgeDrawer
{
    static int Clamp(int x,int lo,int hi)=>Math.Max(lo,Math.Min(hi,x));
    static long Clamp(long x,long lo,long hi)=>Math.Max(lo,Math.Min(hi,x));
    public const int DwellOpenMs = 45;
    public const int LeaveCloseMs = 120;
    public const int AnimDurationMs = 85;
    public const int ClickGraceMs = 400;
    public const int DockSwitchGraceMs = 500;
    public const int ToggleGraceMs = 600;

    bool _inDrawerMode;
    bool _hadWindowedPanel;
    bool _targetExpanded;
    bool _lastDockLeft;
    double _progress;
    long _lastTickMs;
    long _edgeEnterMs;
    long _leaveMs;
    long _graceUntilMs;

    public bool InDrawerMode => _inDrawerMode;
    public bool TargetExpanded => _targetExpanded;

    public void ResetHidden()
    {
        _targetExpanded = false;
        _progress = 0;
        _edgeEnterMs = 0;
        _leaveMs = 0;
        _graceUntilMs = 0;
        _lastTickMs = 0;
    }

    public void NotifyDockSwitched(long nowMs, bool dockLeft)
    {
        _lastDockLeft = dockLeft;
        if (_inDrawerMode && (_targetExpanded || _progress > 0))
        {
            _targetExpanded = true;
            _leaveMs = 0;
            _graceUntilMs = nowMs + DockSwitchGraceMs;
        }
    }

    public void ForceExpand(long nowMs)
    {
        if (!_inDrawerMode) return;
        _targetExpanded = true;
        _edgeEnterMs = 0;
        _leaveMs = 0;
        _graceUntilMs = nowMs + ClickGraceMs;
    }

    public void ForceToggle(long nowMs)
    {
        if (!_inDrawerMode) return;
        if (_targetExpanded)
        {
            _targetExpanded = false;
            _edgeEnterMs = 0;
            _leaveMs = 0;
            _graceUntilMs = 0;
        }
        else
        {
            _targetExpanded = true;
            _edgeEnterMs = 0;
            _leaveMs = 0;
            _graceUntilMs = nowMs + ToggleGraceMs;
        }
    }

    public DrawerFrame Step(in DrawerInput input)
    {
        double scale = input.Scale > 0 ? input.Scale : 1.0;
        bool isFullscreen = !input.Standalone &&
            input.Game.Width >= input.Bounds.Width - 6 &&
            input.Game.Height >= input.Bounds.Height - 6;
        Box area = isFullscreen ? input.Bounds : input.Work;

        int width = Math.Min((int)Math.Round(460 * scale), Math.Max(1, area.Width));
        int height = Math.Min(area.Height, input.Standalone
            ? (int)Math.Round(820 * scale)
            : Math.Max((int)Math.Round(440 * scale), input.Game.Height));

        int right = input.Game.R + 2;
        int before = input.Game.L - width - 2;
        bool fitsRight = right + width <= area.R;
        bool fitsLeft = before >= area.L;
        bool drawerMode = !input.Standalone && !fitsRight && !fitsLeft;

        if (!drawerMode)
        {
            _inDrawerMode = false;
            _hadWindowedPanel = !input.Standalone;
            _targetExpanded = true;
            _progress = 1.0;
            _edgeEnterMs = 0;
            _leaveMs = 0;
            _graceUntilMs = 0;
            _lastTickMs = input.NowMs;
            _lastDockLeft = input.DockLeft;

            int x = input.Standalone
                ? area.R - width - (int)Math.Round(12 * scale)
                : input.DockLeft
                    ? (fitsLeft ? before : fitsRight ? right : input.Game.L)
                    : (fitsRight ? right : fitsLeft ? before : input.Game.R - width);
            int y = input.Standalone ? area.T + (int)Math.Round(60 * scale) : input.Game.T;
            x = Clamp(x, area.L, area.R - width);
            y = Clamp(y, area.T, area.B - height);
            return new DrawerFrame(false, true, false, false, true, x, y, width, height, 0, width, default);
        }

        if (!_inDrawerMode)
        {
            _inDrawerMode = true;
            _lastDockLeft = input.DockLeft;
            _targetExpanded = input.Pinned;
            // When transitioning live from a visible windowed overlay into maximized/windowed-fullscreen,
            // glide smoothly into the edge bookmark so the user sees where it tucked instead of vanishing.
            _progress = input.Pinned || _hadWindowedPanel ? 1.0 : 0.0;
            _hadWindowedPanel = false;
            _edgeEnterMs = 0;
            _leaveMs = 0;
            _graceUntilMs = 0;
            _lastTickMs = input.NowMs;
        }
        else if (_lastDockLeft != input.DockLeft)
        {
            NotifyDockSwitched(input.NowMs, input.DockLeft);
        }

        // Anchor to the active edge of the game window clamped inside the monitor area,
        // so both fullscreen and slightly-inset large windowed games place the bookmark flush on the game edge.
        int edgeRight = Clamp(input.Game.R, area.L + width, area.R);
        int edgeLeft = Clamp(input.Game.L, area.L, area.R - width);
        int panelY = Clamp(isFullscreen ? area.T : input.Game.T, area.T, area.B - height);
        int expandedX = input.DockLeft ? edgeLeft : edgeRight - width;

        // The collapsed entry is a native-drawn 220:500 jade slip. Keep its
        // 220:500 aspect and leave a practical minimum size for the calligraphy.
        int tabW = Math.Max(46, (int)Math.Round(46 * scale));
        int tabH = Math.Min(height, Math.Max(1, (int)Math.Round(tabW * 500.0 / 220.0)));
        int tabX = input.DockLeft ? edgeLeft : edgeRight - tabW;
        int tabY = panelY + (height - tabH) / 2;
        Box tabBox = new(tabX, tabY, tabX + tabW, tabY + tabH);

        int edgePx = Math.Max(10, (int)Math.Round(10 * scale));
        bool inVerticalRange = input.CursorY >= panelY && input.CursorY < panelY + height;
        bool huggingEdge = inVerticalRange && (input.DockLeft
            ? (input.CursorX >= edgeLeft && input.CursorX < edgeLeft + edgePx)
            : (input.CursorX >= edgeRight - edgePx && input.CursorX < edgeRight));
        bool nearEdge = huggingEdge || tabBox.Contains(input.CursorX, input.CursorY);

        int innerGrace = Math.Max(4, (int)Math.Round(4 * scale));
        bool inExpanded = inVerticalRange && (input.DockLeft
            ? (input.CursorX >= edgeLeft && input.CursorX < expandedX + width + innerGrace)
            : (input.CursorX >= expandedX - innerGrace && input.CursorX < edgeRight));

        bool prevTarget = _targetExpanded;
        if (input.Pinned)
        {
            _targetExpanded = true;
            _edgeEnterMs = 0;
            _leaveMs = 0;
            _graceUntilMs = 0;
        }
        else if (!_targetExpanded)
        {
            _leaveMs = 0;
            if (nearEdge)
            {
                if (_edgeEnterMs == 0) _edgeEnterMs = input.NowMs;
                if (input.NowMs - _edgeEnterMs >= DwellOpenMs)
                {
                    _targetExpanded = true;
                    _edgeEnterMs = 0;
                }
            }
            else
            {
                _edgeEnterMs = 0;
            }
        }
        else
        {
            // Once the cursor actually visits the expanded panel, drop any click/toggle grace
            // so moving back out to the game collapses immediately after LeaveCloseMs.
            if (inExpanded) _graceUntilMs = 0;
            bool holdOpen = inExpanded || input.InputLocked || input.MouseDown || input.NowMs < _graceUntilMs;
            if (holdOpen)
            {
                _leaveMs = 0;
            }
            else
            {
                if (_leaveMs == 0) _leaveMs = input.NowMs;
                else if (input.NowMs - _leaveMs >= LeaveCloseMs)
                {
                    _targetExpanded = false;
                    _leaveMs = 0;
                    _edgeEnterMs = 0;
                }
            }
        }

        long dt = _lastTickMs == 0 ? 0 : Clamp(input.NowMs - _lastTickMs, 0, 250);
        if (prevTarget != _targetExpanded) dt = Math.Min(dt, 16);
        _lastTickMs = input.NowMs;
        double step = dt / (double)AnimDurationMs;
        if (_targetExpanded) _progress = Math.Min(1.0, _progress + step);
        else _progress = Math.Max(0.0, _progress - step);

        bool animating = _targetExpanded ? _progress < 1.0 : _progress > 0.0;
        if (_progress <= 0.0)
        {
            return new DrawerFrame(true, false, true, false, false, expandedX, panelY, width, height, 0, width, tabBox);
        }

        double eased = _targetExpanded
            ? 1.0 - Math.Pow(1.0 - _progress, 3)
            : Math.Pow(_progress, 3);
        int visibleW = Clamp((int)Math.Round(width * eased), 1, width);
        int panelX = input.DockLeft ? edgeLeft - (width - visibleW) : edgeRight - visibleW;
        int clipL = input.DockLeft ? width - visibleW : 0;
        int clipR = input.DockLeft ? width : visibleW;
        return new DrawerFrame(true, true, false, animating, _progress >= 1.0, panelX, panelY, width, height, clipL, clipR, tabBox);
    }
}
