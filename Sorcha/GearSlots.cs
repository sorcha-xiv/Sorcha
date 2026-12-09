using System.Text;

namespace Sorcha;

// The gear slots a gear mod replaces, read from its "affects" text. XIV Mod Archive's uploaders type the replaced game
// items there in their own words ("Amaurotine Ring of Aiming [BOTH]", "Urban Coat, Rebel Coat, Urban Boots",
// "claws_of_the_beast"), and its search cannot filter by slot, so the slots are only shown (a card's hover preview and
// details), never used to filter. An item name found word for word gives its slots; anything else gives none rather
// than a guess. The names are the game's English ones, the language XMA's text is written in. The slot is where the
// mod is worn, which can differ from what it looks like: a tail mod may replace a ring, and show only with that ring on.
internal sealed class GearSlots
{
    // The longest item name looked for, in words ("Augmented Ironworks Ring of Aiming" has 5).
    private const int MaxWords = 8;

    // The Clothes tabs' names, in their order (AppearanceNavigation).
    private static readonly (ModCategory Slot, string Name)[] SlotNames =
    [
        (ModCategory.Headwear, "Hat"),
        (ModCategory.Chest, "Chest"),
        (ModCategory.Hands, "Hands"),
        (ModCategory.Legs, "Legs"),
        (ModCategory.Feet, "Feet"),
        (ModCategory.Accessories, "Accessories"),
    ];

    private readonly Dictionary<string, ModCategory> items = new(StringComparer.Ordinal);

    // names: every gear item's English name with its slot flags; flags other than the slots are dropped.
    public GearSlots(IEnumerable<(string Name, ModCategory Slots)> names)
    {
        var slots = SlotNames.Aggregate(ModCategory.None, (all, slot) => all | slot.Slot);
        foreach (var (name, flags) in names)
        {
            var key = Normalize(name);
            if (key.Length > 0 && (flags & slots) != 0)
                items[key] = items.GetValueOrDefault(key) | (flags & slots);
        }
    }

    public int Count => items.Count;

    // The slots of the item names in text. A one-word name counts only as the whole text, since single words ("Tail",
    // "Hat") would otherwise match inside unrelated text; the longest name at each word wins.
    public ModCategory Find(string text)
    {
        var words = Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return ModCategory.None;
        if (items.TryGetValue(string.Join(' ', words), out var whole))
            return whole;
        var found = ModCategory.None;
        for (var start = 0; start < words.Length;)
        {
            var matched = 1;
            for (var length = Math.Min(MaxWords, words.Length - start); length >= 2; length--)
            {
                if (!items.TryGetValue(string.Join(' ', words, start, length), out var slots))
                    continue;
                found |= slots;
                matched = length;
                break;
            }
            start += matched;
        }
        return found;
    }

    // The slots as the Clothes tabs name them, in their order; empty for none.
    public static string Describe(ModCategory slots)
        => string.Join(", ", SlotNames.Where(slot => slots.HasFlag(slot.Slot)).Select(slot => slot.Name));

    // Lower case words of letters and digits: apostrophes vanish ("Emperor's" matches "emperors"), anything else
    // separates words ("claws_of_the_beast", "[BOTH]").
    internal static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character))
                builder.Append(char.ToLowerInvariant(character));
            else if (character is not ('\'' or '’'))
                builder.Append(' ');
        }
        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

#if DEBUG
    public static void SelfCheck()
    {
        const ModCategory hat = ModCategory.Clothing | ModCategory.Headwear;
        var gear = new GearSlots(
        [
            ("Amaurotine Ring of Aiming", ModCategory.Clothing | ModCategory.Accessories),
            ("Urban Coat", ModCategory.Clothing | ModCategory.Chest),
            ("Urban Boots", ModCategory.Clothing | ModCategory.Feet),
            ("Boulevardier's Hat", hat),
            ("Claws of the Beast", ModCategory.Clothing | ModCategory.Hands),
            ("Bandana", hat),
            ("Toad Head", hat),
            ("Toad Head", ModCategory.Clothing | ModCategory.Chest),
            ("Ironworks Magitek Rifle", ModCategory.Other),
        ]);
        if (gear.Find("Amaurotine Ring of Aiming [BOTH]") != ModCategory.Accessories
            || gear.Find("Urban Coat, Rebel Coat, Urban Boots, Boulevardier's Hat, The Emperor") != (ModCategory.Chest | ModCategory.Feet | ModCategory.Headwear)
            || gear.Find("claws_of_the_beast") != ModCategory.Hands || gear.Find("BOULEVARDIERS HAT") != ModCategory.Headwear)
            throw new InvalidOperationException("Item names in a mod's affects text must give their slots, whatever the separators and case.");
        if (gear.Find("bandana") != ModCategory.Headwear || gear.Find("red bandana set") != ModCategory.None)
            throw new InvalidOperationException("A one-word item name must count only as the whole text.");
        if (gear.Find("toad head") != (ModCategory.Headwear | ModCategory.Chest) || gear.Find("Ironworks Magitek Rifle") != ModCategory.None
            || gear.Find("all hair") != ModCategory.None || gear.Find(string.Empty) != ModCategory.None || gear.Count != 7)
            throw new InvalidOperationException("Only gear slots count, joined for a name in several slots.");
        if (Describe(ModCategory.Clothing | ModCategory.Feet | ModCategory.Headwear) != "Hat, Feet" || Describe(ModCategory.Clothing) != string.Empty)
            throw new InvalidOperationException("Slots must be named as the Clothes tabs, in their order.");
    }
#endif
}
