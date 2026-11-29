// =========================================================================
// PetBondingPotion.cs — one drop and the bond is made.
//
// Feeding a pet twice, BondingDelay apart, is the whole bonding ritual the
// engine has (BaseCreature.CheckFeed): the first meal stamps BondingBegin,
// a meal after the delay sets IsBonded and sends 1049666. On this shard the
// delay is ten minutes (patch 0013) — short, but still ten minutes of
// standing next to a llama, twice, and only if the pet takes the food.
//
// This potion is for the player who has the pet, has the food, and would
// rather not wait: it writes the same two fields the second feeding writes.
// Nothing else about the creature changes, and everything a bonded pet
// already gets comes with it — it no longer drops its own loot, it survives
// its owner's death instead of going feral, and when it dies it becomes a
// dead pet that bandages or a healer can bring back (PetResurrectGump).
//
// It refuses the same creatures bonding itself refuses: summoneds are not
// bondable (IsBondable), living pets only (1049668), and the pet has to be
// yours. If an admin turns bonding off with taming.enableBonding=false,
// IsBondable goes false and this potion stops working with it, rather than
// writing a bonded state the server has said it does not want.
// =========================================================================

using System;
using ModernUO.Serialization;
using Server.Mobiles;

namespace Server.CustomBots
{
    [SerializationGenerator(0, false)]
    public partial class BondingPotion : Item
    {
        [Constructible]
        public BondingPotion(int amount = 1) : base(0xF0D)
        {
            Hue = 0x4AB;
            Stackable = true;
            Amount = amount;
        }

        public override string DefaultName => "a pet bonding potion";

        public override double DefaultWeight => 1.0;

        public override void OnDoubleClick(Mobile from)
        {
            if (!Movable)
            {
                return;
            }

            if (!IsChildOf(from.Backpack))
            {
                from.SendLocalizedMessage(1042001); // That must be in your pack for you to use it.
                return;
            }

            from.SendMessage(0x35, "Target the pet you wish to bond with.");
            from.Target = new PetTarget(this, Bond);
        }

        private void Bond(Mobile from, BaseCreature pet)
        {
            if (TryBond(from, pet))
            {
                from.PlaySound(0x2D6);
                Consume();
            }
        }

        public static bool TryBond(Mobile from, BaseCreature pet)
        {
            if (!from.CheckAlive())
            {
                return false;
            }

            if (!pet.Controlled || pet.ControlMaster != from)
            {
                PetShrink.Tell(from, 0x22, "That is not your pet.");
                return false;
            }

            if (pet.Summoned || !pet.IsBondable)
            {
                PetShrink.Tell(from, 0x22, "That creature cannot form a bond.");
                return false;
            }

            if (pet.IsDeadPet || !pet.Alive)
            {
                from.SendLocalizedMessage(1049668); // Living pets only, please.
                return false;
            }

            if (pet.IsBonded)
            {
                PetShrink.Tell(from, 0x22, $"{pet.Name} is already bonded to you.");
                return false;
            }

            // Exactly what the second feeding writes.
            pet.IsBonded = true;
            pet.BondingBegin = DateTime.MinValue;

            pet.FixedEffect(0x376A, 10, 16, 0x8A5, 0);
            from.SendLocalizedMessage(1049666); // Your pet has bonded with you!

            return true;
        }
    }
}
