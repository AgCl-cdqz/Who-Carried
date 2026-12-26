namespace WhoCarried.Core;

public static class BlockGift
{
    public static int Bonus(decimal modifiedAmount, decimal gifted, decimal multiplier, int finalBlock)
    {
        if (modifiedAmount <= 0m || gifted <= 0m || finalBlock <= 0) return 0;
        decimal without = Math.Max(0m, modifiedAmount - gifted * Math.Max(0m, multiplier));
        int blockWithout = Math.Min((int)without, finalBlock);
        return Math.Max(0, finalBlock - blockWithout);
    }
}
