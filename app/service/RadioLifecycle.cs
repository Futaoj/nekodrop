// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop.Service;

// Supervisor holds its state lock across these transitions. Stops can overlap
// while waiting for the launch gate. Only the final stop may restart a radio.
internal sealed class RadioLifecycle
{
    int _stops;
    bool _startAfterStop, _suspended, _resumeWanted;
    public bool ShuttingDown { get; private set; }

    public bool RequestStart()
    {
        if (ShuttingDown || _suspended) return false;
        if (_stops == 0) return true;
        _startAfterStop = true;
        return false;
    }

    public void BeginStop()
    {
        _stops++;
        _startAfterStop = false;
    }

    public bool EndStop()
    {
        if (--_stops != 0) return false;
        bool restart = _startAfterStop && !ShuttingDown && !_suspended;
        _startAfterStop = false;
        return restart;
    }

    public bool Suspend(bool wanted)
    {
        if (_suspended || ShuttingDown) return false;
        _suspended = true;
        _resumeWanted = wanted;
        return true;
    }

    public bool Resume(out bool wanted)
    {
        wanted = _resumeWanted;
        if (!_suspended || ShuttingDown) return false;
        _suspended = false;
        return true;
    }

    public bool Shutdown()
    {
        if (ShuttingDown) return false;
        ShuttingDown = true;
        return true;
    }
}
