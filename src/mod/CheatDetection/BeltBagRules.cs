namespace ServerSanity
{
    /// <summary>
    /// What can't be put in a belt bag. Checked with the rest of what players send, in <see cref="RemoteInteraction"/>.
    ///
    /// Game code (BeltBagItem.ItemInteractLeftRight of the installed game, checked): the player's own game refuses scrap, a
    /// body, the baby Maneater, and anything when there are 15 items in the bag. The host checks none of that. Only the
    /// player who holds the bag adds to it, one item at a time, so the host never has fewer items in it than they do.
    /// </summary>
    internal static class BeltBagRules
    {
        internal const string Request = "TryAddObjectToBagServerRpc";

        private const int Most = 15;
        private const int BabyManeater = 123984, Body = 819501; // item ids

        internal static bool Broken(BeltBagItem bag, GrabbableObject item, out string cheat, out string what)
        {
            cheat = what = null;
            if (item == null || item.itemProperties == null || bag.objectsInBag.Contains(item)) return false;
            Item kind = item.itemProperties;
            if (kind.isScrap || kind.itemId == BabyManeater || kind.itemId == Body)
            {
                cheat = "cheat beltbag scrap";
                what = $"put {kind.itemName} in a belt bag, which can't hold that";
            }
            else if (bag.objectsInBag.Count >= Most)
            {
                cheat = "cheat beltbag overfill";
                what = $"put {kind.itemName} in a full belt bag";
            }
            return cheat != null;
        }
    }
}
