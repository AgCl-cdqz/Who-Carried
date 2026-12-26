namespace WhoCarried.Core;

public sealed class AssistPile
{
    private readonly List<(ulong? Giver, decimal Share)> _shares = new();
    private readonly TieTurns _ties = new();
    private const decimal Dust = 0.000001m;

    public void Add(ulong? giver, int stacks, int pileAfter)
    {
        if (stacks <= 0) return;
        ShrinkTo(pileAfter - stacks);
        int at = _shares.FindIndex(s => s.Giver == giver);
        if (at < 0) _shares.Add((giver, stacks));
        else _shares[at] = (giver, _shares[at].Share + stacks);
    }

    public void Add(IReadOnlyList<(ulong? Giver, int Stacks)> parts, int pileAfter)
    {
        int size = pileAfter - parts.Sum(p => Math.Max(0, p.Stacks));
        foreach ((ulong? giver, int stacks) in parts)
        {
            if (stacks <= 0) continue;
            Add(giver, stacks, size += stacks);
        }
    }

    public IReadOnlyDictionary<ulong, int> Credit(int pileNow, int damage)
    {
        ShrinkTo(pileNow);
        var credits = new Dictionary<ulong, int>();
        if (damage <= 0 || _shares.Count == 0) return credits;
        int[] points = _ties.Split(damage, _shares.Select(s => s.Share).ToList());
        for (int i = 0; i < _shares.Count; i++)
            if (_shares[i].Giver is ulong giver && points[i] > 0)
                credits[giver] = credits.GetValueOrDefault(giver) + points[i];
        return credits;
    }

    private void ShrinkTo(int amount)
    {
        if (amount <= 0)
        {
            _shares.Clear();
            _ties.Reset();
            return;
        }
        decimal total = _shares.Sum(s => s.Share);
        if (total > amount + Dust)
        {
            for (int i = 0; i < _shares.Count; i++)
                _shares[i] = (_shares[i].Giver, _shares[i].Share * amount / total);
        }
        else if (total < amount - Dust)
        {
            decimal unseen = amount - total;
            int at = _shares.FindIndex(s => s.Giver == null);
            if (at < 0) _shares.Add((null, unseen));
            else _shares[at] = (null, _shares[at].Share + unseen);
        }
    }
}
