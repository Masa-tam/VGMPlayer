namespace VGMPlayer.Core;

/// <summary>
/// Non-repeating Fisher-Yates shuffle queue.
/// Plays every track exactly once per cycle and avoids immediate repeat across cycle boundaries.
/// </summary>
public sealed class ShuffleQueue
{
    private readonly List<int> _order = [];
    private int _position = -1;

    public int Count => _order.Count;
    public int Position => _position;
    public IReadOnlyList<int> Order => _order;

    public void Reset(int count, int currentIndex, Random rng)
    {
        _order.Clear();
        _position = -1;
        if (count <= 0)
            return;

        if (currentIndex >= 0 && currentIndex < count)
        {
            _order.Add(currentIndex);
            var rest = new List<int>(count - 1);
            for (int i = 0; i < count; i++)
            {
                if (i != currentIndex)
                    rest.Add(i);
            }
            ShuffleInPlace(rest, rng);
            _order.AddRange(rest);
        }
        else
        {
            for (int i = 0; i < count; i++)
                _order.Add(i);
            ShuffleInPlace(_order, rng);
        }

        _position = 0;
    }

    public int? Next(int count, int currentIndex, bool allowWrap, Random rng)
    {
        if (count <= 0)
            return null;

        if (_order.Count != count)
            Reset(count, currentIndex, rng);

        if (_position + 1 < _order.Count)
        {
            _position++;
            return _order[_position];
        }

        if (!allowWrap)
            return null;

        _order.Clear();
        for (int i = 0; i < count; i++)
            _order.Add(i);
        ShuffleInPlace(_order, rng);

        if (count > 1 && _order[0] == currentIndex)
        {
            int swapIdx = rng.Next(1, count);
            (_order[0], _order[swapIdx]) = (_order[swapIdx], _order[0]);
        }

        _position = 0;
        return _order[0];
    }

    public int Previous(int count, int currentIndex, Random rng)
    {
        if (count <= 0)
            return -1;

        if (_order.Count != count)
            Reset(count, currentIndex, rng);

        _position = _position > 0 ? _position - 1 : _order.Count - 1;
        return _order[_position];
    }

    private static void ShuffleInPlace(List<int> list, Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
