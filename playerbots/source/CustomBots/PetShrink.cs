// =========================================================================
// PetShrink.cs — shrink a pet into a pocket-sized statuette, and carry it
// home in one hand.
//
// T2A has no stables worth the walk and no way to take a bonded friend
// down a dungeon stair. The trick here is the one the animal trainer
// already uses every day: take the creature out of the world without
// killing it. That sequence is copied from AnimalTrainer.EndStable, line
// for line, because it is the only pet lifecycle the engine is known to
// survive:
//
//     pet.ControlTarget = null; pet.ControlOrder = Stay;
//     pet.Internalize();              // Map.Internal — off every sector
//     pet.SetControlMaster(null);     // frees the follower slots
//     pet.IsStabled = true;           // no delete timer, no loyalty drain
//     pet.StabledBy = owner;
//
// Nothing about the creature is deleted, so hits, stamina, mana, skills,
// name, hue and bonded state all come back exactly as they went in.
// Restoring is AnimalTrainer.DoClaim again: SetControlMaster(owner), then
// MoveToWorld at the owner's feet, then IsStabled = false.
//
// Two things differ from the stables, and both are about lifetime.
//
// 1. WHO OWNS THE CREATURE. The stables keep theirs in PlayerMobile.Stabled
//    (a serialized Mobile list) and re-apply IsStabled = true to every
//    entry after a world load. We keep ours in ShrunkPetItem._pet — a
//    serialized Mobile reference — and ShrunkPetItem.Initialize() re-applies
//    IsStabled once the world is up. That re-apply is not cosmetic:
//    BaseCreature does NOT serialize IsStabled. Without it, a statue that
//    crossed a save would come back with IsStabled = false, and
//    BaseCreature.Deserialize starts a three-day delete timer for any
//    uncontrolled creature that still has a LastOwner. The pet would
//    quietly cease to exist three days later, and nobody would know why.
//
// 2. WHAT HAPPENS WHEN THE STATUE GOES. A stabled pet is safe because the
//    player's list cannot be deleted. A statue can: a GM can [remove it, a
//    player can drop it in a trash barrel, a dupe check can eat it.
//    ShrunkPetItem.OnDelete therefore deletes the creature it holds, so a
//    removed statue leaves no orphan parked on Map.Internal for the life of
//    the shard.
//
// Statues are blessed. A dead player's corpse drops one and a corpse
// decays; losing a bonded friend to a decay timer is exactly the accident
// nobody means and nobody forgives. The potion and the leash are ordinary
// loot, which is the point of paying for them.
//
// Art: ShrinkTable maps the pet's body to a statuette item id, so a horse
// becomes something that looks like a horse. No pet is ever refused over
// art — an unlisted body falls back on its body type (animal, monster) and
// an unknown type on a plain statue.
// =========================================================================

using System;
using System.Collections.Generic;
using ModernUO.Serialization;
using Server.Mobiles;
using Server.Targeting;

namespace Server.CustomBots
{
    public static class PetShrinkTable
    {
        // Statue shown when nothing is known about the body at all.
        public const int DefaultItemID = 0x2106;

        // Statue for an animal body we have no line for: the llama statuette
        // is the one generic four-legged animal figurine in the art set.
        public const int DefaultAnimalItemID = 0x20F6;

        // Statue for a monster body we have no line for: the ettin stands in
        // for "some big thing" better than a skeleton does.
        public const int DefaultMonsterItemID = 0x20D8;

        // body id -> statuette item id. Body ids are the ones the creature
        // classes actually assign (Horse picks from 0xC8/0xE2/0xE4/0xCC,
        // PackHorse is 0x123, Dragon 0xC/0x3B, Drake 0x3C/0x3D, and so on);
        // the statuette ids are the ones in MonsterStatuetteInfo. Every key
        // here appears exactly once — the dictionary is built once at type
        // load, and a duplicate key would throw.
        private static readonly Dictionary<int, int> _figurines = new()
        {
            // Horses, pack horses, war horses, nightmares, the ethereal and
            // the horned mounts — a standing steed figure.
            { 0xC8, 0x3FFE }, { 0xE2, 0x3FFE }, { 0xE4, 0x3FFE }, { 0xCC, 0x3FFE },
            { 0x123, 0x3FFE }, { 0x76, 0x3FFE }, { 0x77, 0x3FFE }, { 0x78, 0x3FFE },
            { 0x79, 0x3FFE }, { 0x74, 0x3FFE }, { 0xB2, 0x3FFE }, { 0xB3, 0x3FFE },
            { 0x75, 0x3FFE }, { 0xBE, 0x3FFE }, { 0x319, 0x3FFE }, { 0x7A, 0x3FFE },
            { 0x84, 0x3FFE },

            // Long necks.
            { 0xDC, 0x20F6 }, { 0x124, 0x20F6 }, { 0xEA, 0x20F6 }, { 0xED, 0x20F6 },

            // Ostards — small, fast, bird-like.
            { 0xDA, 0x20F9 }, { 0xDB, 0x20F9 }, { 0xD2, 0x20F9 }, { 0xF3, 0x20F9 },

            // Ridgebacks — lizards that run on four legs.
            { 0xBB, 0x20DA }, { 0xBC, 0x20DA },

            // Hooved stock: cow, bull, sheep, pig, goats, boar.
            { 0xD8, 0x2103 }, { 0xE7, 0x2103 }, { 0xCF, 0x2103 }, { 0xCB, 0x2103 },
            { 0xD1, 0x2103 }, { 0x58, 0x2103 }, { 0x122, 0x2103 },

            // Cats and dogs and the things that hunt with them.
            { 0xC9, 0x4688 }, { 0xD9, 0x2122 }, { 0xE1, 0x2122 }, { 0x63, 0x2122 },
            { 0x17, 0x2122 }, { 0xD6, 0x2122 }, { 0xFA, 0x2122 },

            // Rats get the ratman: the only rat-shaped figure there is.
            { 0xEE, 0x20E3 },

            // Small critters.
            { 0xCD, 0x20F9 }, { 0xD0, 0x20F9 },

            // Bears.
            { 0xA7, 0x20F5 }, { 0xD3, 0x20F5 }, { 0xD4, 0x20F5 }, { 0xD5, 0x20F5 },

            // Serpents of every size, alligators and sea serpents.
            { 0xCA, 0x20DA }, { 0x15, 0x20DA }, { 0x59, 0x20DA }, { 0x5A, 0x20DA },
            { 0x96, 0x20DA }, { 0x5C, 0x20DA },

            // Dragons of every colour, and the skeletal one.
            { 0xC, 0x20D6 }, { 0x3B, 0x20D6 }, { 0x3C, 0x20D6 }, { 0x3D, 0x20D6 },
            { 0x67, 0x20D6 }, { 0x68, 0x20E7 },

            // Slimes and beetles.
            { 0x33, 0x20E8 }, { 0x317, 0x25C4 }, { 0xA9, 0x25C4 }, { 0xF2, 0x25C4 },
            { 0xF4, 0x25C4 },

            { 0x90, 0x25BA }
        };

        public static int Lookup(Body body)
        {
            if (_figurines.TryGetValue(body.BodyID, out var itemID))
            {
                return itemID;
            }

            if (body.IsAnimal)
            {
                return DefaultAnimalItemID;
            }

            return body.IsMonster ? DefaultMonsterItemID : DefaultItemID;
        }
    }

    // The shared checks, so the potion, the leash and the bonding potion all
    // refuse the same things with the same words.
    public static class PetShrink
    {
        public static void Tell(Mobile from, int hue, string text)
        {
            // Bots have no NetState and SendMessage would dereference it.
            if (from?.NetState != null)
            {
                from.SendMessage(hue, text);
            }
        }

        // Take the pet out of the world and put a statuette in the pack.
        // Returns true only when the pet is inside the statuette.
        public static bool TryShrink(Mobile from, BaseCreature pet)
        {
            if (!from.CheckAlive())
            {
                return false;
            }

            if (!pet.Controlled || pet.ControlMaster != from)
            {
                Tell(from, 0x22, "That is not your pet.");
                return false;
            }

            if (pet.Summoned)
            {
                Tell(from, 0x22, "Summoned creatures cannot be shrunk.");
                return false;
            }

            if (pet.IsDeadPet || !pet.Alive)
            {
                from.SendLocalizedMessage(1049668); // Living pets only, please.
                return false;
            }

            if (pet is BaseMount { Rider: not null })
            {
                Tell(from, 0x22, "You have to dismount that creature first.");
                return false;
            }

            if (pet.Backpack?.Items.Count > 0)
            {
                from.SendLocalizedMessage(1042563); // You need to unload your pet.
                return false;
            }

            // Same rule the animal trainer uses: a pet mid-fight stays where
            // the fight is. Without it a player can yank a pet out from under
            // its own combat and leave the aggressor swinging at nothing.
            if (pet.Combatant != null && pet.InRange(pet.Combatant, 12) && pet.Map == pet.Combatant.Map)
            {
                from.SendLocalizedMessage(1042564); // I'm sorry. Your pet seems to be busy.
                return false;
            }

            var backpack = from.Backpack;

            if (backpack == null)
            {
                Tell(from, 0x22, "You have nowhere to put the statuette.");
                return false;
            }

            var statue = new ShrunkPetItem();

            // Drop it in the pack BEFORE taking the pet. If the pack is full
            // the statuette is deleted and nothing has happened yet.
            if (!backpack.TryDropItem(from, statue, false))
            {
                statue.Delete();
                Tell(from, 0x22, "There is no room in your pack for the statuette.");
                return false;
            }

            statue.Capture(pet, from);

            return true;
        }
    }

    // A pet, folded into a figurine. Double-click puts it back on the ground
    // at your feet.
    [SerializationGenerator(0, false)]
    public partial class ShrunkPetItem : Item
    {
        // The creature, parked on Map.Internal exactly the way a stabled pet
        // is. Field order is the save format: indices never move.
        [SerializableField(0, setter: "private")]
        [SerializedCommandProperty(AccessLevel.GameMaster)]
        private Mobile _petRef;

        [SerializableField(1, setter: "private")]
        [SerializedCommandProperty(AccessLevel.GameMaster)]
        private Mobile _owner;

        // Kept apart from the creature so an emptied statuette can still say
        // whose pet it used to be.
        [SerializableField(2, setter: "private")]
        private string _petName;

        public BaseCreature Pet => PetRef as BaseCreature;

        [Constructible]
        public ShrunkPetItem() : base(PetShrinkTable.DefaultItemID)
        {
            Weight = 1.0;
            LootType = LootType.Blessed;
        }

        public override string DefaultName => "a shrunken pet";

        // Called once the statuette is already in the pack. Everything that
        // cannot be undone happens from here down.
        public void Capture(BaseCreature pet, Mobile owner)
        {
            PetRef = pet;
            Owner = owner;
            PetName = pet.Name;

            ItemID = PetShrinkTable.Lookup(pet.Body);
            Hue = pet.Hue;

            pet.ControlTarget = null;
            pet.ControlOrder = OrderType.Stay;

            pet.Internalize();
            pet.SetControlMaster(null);

            pet.IsStabled = true;
            pet.StabledBy = owner;
            pet.Loyalty = BaseCreature.MaxLoyalty;

            InvalidateProperties();
        }

        public override void OnDoubleClick(Mobile from)
        {
            if (Deleted || from == null)
            {
                return;
            }

            if (!IsChildOf(from.Backpack))
            {
                from.SendLocalizedMessage(1042001); // That must be in your pack for you to use it.
                return;
            }

            var pet = Pet;

            if (pet == null || pet.Deleted)
            {
                PetShrink.Tell(from, 0x22, "The statuette is empty.");
                return;
            }

            if (Owner != null && Owner != from)
            {
                PetShrink.Tell(from, 0x22, "That statuette belongs to someone else.");
                return;
            }

            if (!from.CheckAlive())
            {
                return;
            }

            if (from.Map == null || from.Map == Map.Internal ||
                from.Map.CanFit(from.Location, 16, false, false) != true)
            {
                PetShrink.Tell(from, 0x22, "There is no room here for that creature.");
                return;
            }

            // Sends 1049607 (too many followers) and refuses by itself.
            if (!pet.SetControlMaster(from))
            {
                return;
            }

            pet.ControlTarget = from;
            pet.ControlOrder = OrderType.Follow;

            pet.MoveToWorld(from.Location, from.Map);

            pet.IsStabled = false;
            pet.StabledBy = null;
            pet.Loyalty = BaseCreature.MaxLoyalty;

            Effects.PlaySound(from.Location, from.Map, 0x214);
            from.FixedParticles(0x373A, 10, 15, 5018, EffectLayer.Waist);

            PetShrink.Tell(from, 0x40, $"{pet.Name} steps out of the statuette beside you.");

            // The statuette has done its job. Clear the reference first so
            // OnDelete does not take the pet back out of the world.
            PetRef = null;
            Delete();
        }

        public override void OnDelete()
        {
            var pet = Pet;

            PetRef = null;
            Owner = null;
            PetName = null;

            if (pet?.Deleted == false)
            {
                pet.IsStabled = false;
                pet.Delete();
            }

            base.OnDelete();
        }

        public override void AddNameProperty(IPropertyList list)
        {
            if (string.IsNullOrEmpty(PetName))
            {
                base.AddNameProperty(list);
                return;
            }

            list.Add($"a statuette of {PetName}");
        }

        public override void GetProperties(IPropertyList list)
        {
            base.GetProperties(list);

            var pet = Pet;

            if (pet == null || pet.Deleted)
            {
                list.Add("empty");
                return;
            }

            list.Add(pet.IsBonded ? "bonded" : "tame");
            list.Add($"hits: {pet.Hits} / {pet.HitsMax}");
            list.Add($"control slots: {pet.ControlSlots}");
        }

        public override void OnSingleClick(Mobile from)
        {
            if (from?.NetState == null)
            {
                return;
            }

            if (string.IsNullOrEmpty(PetName))
            {
                base.OnSingleClick(from);
                return;
            }

            var pet = Pet;

            LabelTo(from, $"a statuette of {PetName}");
            LabelTo(from, pet == null || pet.Deleted ? "empty" : pet.IsBonded ? "bonded" : "tame");
        }

        // World load. IsStabled is not serialized on the creature, so every
        // statue has to hand it back to its pet — otherwise the three-day
        // delete timer BaseCreature.Deserialize starts for an uncontrolled
        // creature with a LastOwner takes the pet away from inside a sealed
        // statuette (see the header).
        public static void Initialize()
        {
            foreach (var item in World.Items.Values)
            {
                if (item is not ShrunkPetItem statue || statue.Deleted)
                {
                    continue;
                }

                var pet = statue.Pet;

                if (pet == null || pet.Deleted)
                {
                    continue;
                }

                pet.IsStabled = true;
                pet.StabledBy = statue.Owner;

                // A statue on Internal is the only place a pet can be; if a
                // bad save ever left one standing in the world, put it away
                // before anything reads its position.
                if (pet.Map != Map.Internal)
                {
                    pet.Internalize();
                }
            }
        }
    }

    // One use, then the bottle is gone.
    [SerializationGenerator(0, false)]
    public partial class ShrinkPotion : Item
    {
        [Constructible]
        public ShrinkPotion(int amount = 1) : base(0xF0D)
        {
            Hue = 0x482;
            Stackable = true;
            Amount = amount;
        }

        public override string DefaultName => "a pet shrink potion";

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

            from.SendMessage(0x35, "Target the pet you wish to shrink.");
            from.Target = new PetTarget(this, Shrink);
        }

        private void Shrink(Mobile from, BaseCreature pet)
        {
            if (PetShrink.TryShrink(from, pet))
            {
                from.PlaySound(0x2D6);
                Consume();
            }
        }
    }

    // The same trick, on a leash: no charges, no bottles, just a rope that
    // keeps working.
    [SerializationGenerator(0, false)]
    public partial class PetLeash : Item
    {
        [Constructible]
        public PetLeash() : base(0x14F8)
        {
            Hue = 0x7A6;
            Weight = 1.0;
        }

        public override string DefaultName => "a pet leash";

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

            from.SendMessage(0x35, "Target the pet you wish to shrink.");
            from.Target = new PetTarget(this, Shrink);
        }

        private void Shrink(Mobile from, BaseCreature pet)
        {
            if (PetShrink.TryShrink(from, pet))
            {
                from.PlaySound(0x2D6);
            }
        }
    }

    // Target cursor shared by the potion and the leash. Base range 2 keeps
    // the pet within arm's reach, the same reach the animal trainer uses.
    internal sealed class PetTarget : Target
    {
        private readonly Item _source;
        private readonly Action<Mobile, BaseCreature> _onPet;

        public PetTarget(Item source, Action<Mobile, BaseCreature> onPet) : base(2, false, TargetFlags.None)
        {
            _source = source;
            _onPet = onPet;
        }

        protected override void OnTarget(Mobile from, object targeted)
        {
            if (_source.Deleted || !_source.IsChildOf(from.Backpack))
            {
                return;
            }

            if (targeted is not BaseCreature pet)
            {
                PetShrink.Tell(from, 0x22, "That is not a pet.");
                return;
            }

            _onPet(from, pet);
        }
    }
}
