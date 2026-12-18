namespace Bun3.Unity.Telemetry
{
    /// <summary>Reduces fast repeated clicks on one control to the first click plus one summary line after the burst ends.</summary>
    sealed class ClickBurst
    {
        internal const double Window = 1.0;

        string _path;
        double _last;
        int _count;

        /// <returns>True when this click is recorded now. endedPath is the burst that just ended (meaningful only for 2 or more clicks).</returns>
        internal bool Register(string clickPath, double now, out string endedPath, out int endedCount)
        {
            endedPath = null;
            endedCount = 0;
            if (_path != null && _path == clickPath && now - _last <= Window)
            {
                _count++;
                _last = now;
                return false;
            }

            if (_path != null && _count >= 2)
            {
                endedPath = _path;
                endedCount = _count;
            }

            _path = clickPath;
            _last = now;
            _count = 1;
            return true;
        }

        /// <returns>True when the summary of a finished burst (2 or more clicks) is recorded.</returns>
        internal bool Tick(double now, out string endedPath, out int endedCount)
        {
            endedPath = null;
            endedCount = 0;
            if (_path == null || now - _last <= Window)
            {
                return false;
            }

            var summarize = _count >= 2;
            if (summarize)
            {
                endedPath = _path;
                endedCount = _count;
            }

            _path = null;
            _count = 0;
            return summarize;
        }
    }
}
