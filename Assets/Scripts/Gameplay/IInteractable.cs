namespace PottersField.Gameplay
{
    /// <summary>
    /// Something in the world a player can aim at and hold Interact on (the fence now; the altar, map and cot
    /// later). Put it on, or above, the collider players aim at. Graves are handled by <see cref="PlayerLoot"/>.
    /// </summary>
    public interface IInteractable
    {
        /// <summary>
        /// What Interact would do for the local player, for the HUD, e.g. "Buy a better shovel (60)".
        /// Null shows nothing. <paramref name="available"/> is false when it can't be done right now.
        /// </summary>
        string GetPrompt(PlayerController player, out bool available);

        /// <summary>Called on the local player's machine when they hold Interact on it; ask the host from here.</summary>
        void Interact(PlayerController player);
    }
}
