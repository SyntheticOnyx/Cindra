using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Cindra.Media
{
    public sealed record EmojiCategory(string NameKey, string Icon, IReadOnlyList<string> Emojis);

    public static class EmojiCatalog
    {
        private static readonly HashSet<int> ColorByDefault = Ranges(
            (0x231A, 0x231B), (0x23E9, 0x23EC), (0x23F0, 0x23F0), (0x23F3, 0x23F3), (0x25FD, 0x25FE),
            (0x2614, 0x2615), (0x2648, 0x2653), (0x267F, 0x267F), (0x2693, 0x2693), (0x26A1, 0x26A1),
            (0x26AA, 0x26AB), (0x26BD, 0x26BE), (0x26C4, 0x26C5), (0x26CE, 0x26CE), (0x26D4, 0x26D4),
            (0x26EA, 0x26EA), (0x26F2, 0x26F3), (0x26F5, 0x26F5), (0x26FA, 0x26FA), (0x26FD, 0x26FD),
            (0x2705, 0x2705), (0x270A, 0x270B), (0x2728, 0x2728), (0x274C, 0x274C), (0x274E, 0x274E),
            (0x2753, 0x2755), (0x2757, 0x2757), (0x2795, 0x2797), (0x27B0, 0x27B0), (0x27BF, 0x27BF),
            (0x2B1B, 0x2B1C), (0x2B50, 0x2B50), (0x2B55, 0x2B55));

        public static bool IsColorByDefault(int codepoint) => ColorByDefault.Contains(codepoint);

        public static IReadOnlyList<EmojiCategory> Categories { get; } = new[]
        {
            Category("emoji.faces", "😀",
                "😀 😃 😄 😁 😆 😅 🤣 😂 🙂 🙃 🫠 😉 😊 😇 🥰 😍 🤩 😘 😗 😚 😙 🥲 😋 😛 😜 🤪 😝 🤑 🤗 🤭 🫢 🫣 " +
                "🤫 🤔 🫡 🤐 🤨 😐 😑 😶 🫥 😏 😒 🙄 😬 🤥 😌 😔 😪 🤤 😴 😷 🤒 🤕 🤢 🤮 🤧 🥵 🥶 🥴 😵 🤯 🤠 🥳 " +
                "🥸 😎 🤓 🧐 😕 🫤 😟 🙁 ☹ 😮 😯 😲 😳 🥺 🥹 😦 😧 😨 😰 😥 😢 😭 😱 😖 😣 😞 😓 😩 😫 🥱 😤 😡 " +
                "😠 🤬 😈 👿 💀 ☠ 💩 🤡 👹 👺 👻 👽 👾 🤖 😺 😸 😹 😻 😼 😽 🙀 😿 😾 🙈 🙉 🙊"),

            Category("emoji.people", "👋",
                "👋 🤚 🖐 ✋ 🖖 🫱 🫲 👌 🤌 🤏 ✌ 🤞 🫰 🤟 🤘 🤙 👈 👉 👆 🖕 👇 ☝ 🫵 👍 👎 ✊ 👊 🤛 🤜 👏 🙌 🫶 " +
                "👐 🤲 🤝 🙏 ✍ 💅 🤳 💪 🦾 🦵 🦶 👂 👃 🧠 🫀 🫁 🦷 🦴 👀 👁 👅 👄 🫦 👶 🧒 👦 👧 🧑 👱 👨 👩 🧓 " +
                "👴 👵 🙍 🙎 🙅 🙆 💁 🙋 🧏 🙇 🤦 🤷 👮 🕵 💂 🥷 👷 🤴 👸 👳 🤵 👰 🎅 🤶 🦸 🦹 🧙 🧚 🧛 🧜 🧝 🧞 " +
                "🧟 💆 💇 🚶 🧍 🧎 🏃 💃 🕺 🕴 👯 🧖 👫 👭 👬 💏 💑 👪 🗣 👤 👥 🫂 👣"),

            Category("emoji.animals", "🐶",
                "🐶 🐱 🐭 🐹 🐰 🦊 🐻 🐼 🐨 🐯 🦁 🐮 🐷 🐽 🐸 🐵 🐒 🐔 🐧 🐦 🐤 🐣 🐥 🦆 🦅 🦉 🦇 🐺 🐗 🐴 🦄 🐝 " +
                "🪱 🐛 🦋 🐌 🐞 🐜 🪰 🪲 🪳 🦟 🦗 🕷 🕸 🦂 🐢 🐍 🦎 🦖 🦕 🐙 🦑 🦐 🦞 🦀 🐡 🐠 🐟 🐬 🐳 🐋 🦈 🐊 " +
                "🐅 🐆 🦓 🦍 🦧 🐘 🦛 🦏 🐪 🐫 🦒 🦘 🐃 🐂 🐄 🐎 🐖 🐏 🐑 🦙 🐐 🦌 🐕 🐩 🐈 🐓 🦃 🦚 🦜 🦢 🦩 🕊 " +
                "🐇 🦝 🦨 🦡 🦫 🦦 🦥 🐁 🐀 🐿 🦔 🐾 🐉 🐲 🌵 🎄 🌲 🌳 🌴 🌱 🌿 ☘ 🍀 🎍 🪴 🍃 🍂 🍁 🍄 🐚 🌾 💐 " +
                "🌷 🌹 🥀 🌺 🌸 🌼 🌻 🌞 🌝 🌛 🌜 🌚 🌕 🌙 🌎 🪐 💫 ⭐ 🌟 ✨ ⚡ ☄ 💥 🔥 🌪 🌈 ☀ 🌤 ⛅ 🌥 ☁ 🌦 " +
                "🌧 ⛈ 🌩 🌨 ❄ ☃ ⛄ 🌬 💨 💧 💦 ☔ 🌊 🌫"),

            Category("emoji.food", "🍔",
                "🍏 🍎 🍐 🍊 🍋 🍌 🍉 🍇 🍓 🫐 🍈 🍒 🍑 🥭 🍍 🥥 🥝 🍅 🍆 🥑 🥦 🥬 🥒 🌶 🫑 🌽 🥕 🫒 🧄 🧅 🥔 🍠 " +
                "🥐 🥯 🍞 🥖 🥨 🧀 🥚 🍳 🧈 🥞 🧇 🥓 🥩 🍗 🍖 🌭 🍔 🍟 🍕 🫓 🥪 🥙 🧆 🌮 🌯 🫔 🥗 🥘 🫕 🥫 🍝 🍜 " +
                "🍲 🍛 🍣 🍱 🥟 🦪 🍤 🍙 🍚 🍘 🍥 🥠 🥮 🍢 🍡 🍧 🍨 🍦 🥧 🧁 🍰 🎂 🍮 🍭 🍬 🍫 🍿 🍩 🍪 🌰 🥜 🍯 " +
                "🥛 🍼 ☕ 🫖 🍵 🧃 🥤 🧋 🍶 🍺 🍻 🥂 🍷 🥃 🍸 🍹 🧉 🍾 🧊 🥄 🍴 🍽 🥣 🥡 🥢 🧂"),

            Category("emoji.activities", "🎮",
                "🎮 🕹 🎲 ♟ 🎯 🎳 🎰 🧩 ⚽ 🏀 🏈 ⚾ 🥎 🎾 🏐 🏉 🥏 🎱 🪀 🏓 🏸 🏒 🏑 🥍 🏏 🪃 🥅 ⛳ 🪁 🏹 🎣 🤿 " +
                "🥊 🥋 🎽 🛹 🛼 🛷 ⛸ 🥌 🎿 ⛷ 🏂 🪂 🏋 🤼 🤸 ⛹ 🤺 🤾 🏌 🏇 🧘 🏄 🏊 🤽 🚣 🧗 🚵 🚴 🏆 🥇 🥈 🥉 " +
                "🏅 🎖 🏵 🎗 🎫 🎟 🎪 🤹 🎭 🩰 🎨 🎬 🎤 🎧 🎼 🎹 🥁 🪘 🎷 🎺 🪗 🎸 🪕 🎻 🎉 🎊 🎈 🎁 🎀 🪄 🎃 🎆 " +
                "🎇 🧨"),

            Category("emoji.travel", "🚗",
                "🚗 🚕 🚙 🚌 🚎 🏎 🚓 🚑 🚒 🚐 🛻 🚚 🚛 🚜 🛴 🚲 🛵 🏍 🛺 🚨 🚔 🚍 🚘 🚖 🚡 🚠 🚟 🚃 🚋 🚞 🚝 🚄 " +
                "🚅 🚈 🚂 🚆 🚇 🚊 🚉 ✈ 🛫 🛬 🛩 💺 🛰 🚀 🛸 🚁 🛶 ⛵ 🚤 🛥 🛳 ⛴ 🚢 ⚓ ⛽ 🚧 🚦 🚥 🚏 🗺 🗿 🗽 " +
                "🗼 🏰 🏯 🏟 🎡 🎢 🎠 ⛲ ⛱ 🏖 🏝 🏜 🌋 ⛰ 🏔 🗻 🏕 ⛺ 🏠 🏡 🏘 🏚 🏗 🏭 🏢 🏬 🏣 🏤 🏥 🏦 🏨 🏪 " +
                "🏫 🏩 💒 🏛 ⛪ 🕌 🕍 🛕 🕋 ⛩ 🌅 🌄 🌠 🌇 🌆 🏙 🌃 🌌 🌉 🌁"),

            Category("emoji.objects", "💡",
                "⌚ 📱 📲 💻 ⌨ 🖥 🖨 🖱 🖲 💽 💾 💿 📀 📼 📷 📸 📹 🎥 📽 🎞 📞 ☎ 📟 📠 📺 📻 🎙 🎚 🎛 🧭 ⏱ ⏲ " +
                "⏰ 🕰 ⌛ ⏳ 📡 🔋 🪫 🔌 💡 🔦 🕯 🧯 🛢 💸 💵 💴 💶 💷 🪙 💰 💳 💎 ⚖ 🪜 🧰 🔧 🔨 ⚒ 🛠 ⛏ 🔩 ⚙ " +
                "🧱 ⛓ 🧲 🔫 💣 🪓 🔪 🗡 ⚔ 🛡 ⚰ 🏺 🔮 📿 🧿 💈 ⚗ 🔭 🔬 🕳 🩹 🩺 💊 💉 🩸 🧬 🦠 🧫 🧪 🌡 🧹 🧺 " +
                "🧻 🚽 🚰 🚿 🛁 🧼 🪒 🧽 🔑 🗝 🚪 🪑 🛋 🛏 🧸 🖼 🪞 🛍 🛒 ✉ 📩 📨 📧 💌 📥 📤 📦 🏷 📫 📮 📜 📃 " +
                "📄 📑 🧾 📊 📈 📉 🗒 🗓 📆 📅 🗑 📇 🗃 🗳 🗄 📋 📁 📂 🗂 🗞 📰 📓 📔 📒 📕 📗 📘 📙 📚 📖 🔖 🔗 " +
                "📎 🖇 📐 📏 🧮 📌 📍 ✂ 🖊 🖋 ✒ 🖌 🖍 📝 ✏ 🔍 🔎 🔒 🔓 👓 🕶 🥽 🥼 🦺 👔 👕 👖 🧣 🧤 🧥 🧦 👗 " +
                "👘 🩳 👙 👚 👛 👜 👝 🎒 👞 👟 🥾 🥿 👠 👡 👢 👑 👒 🎩 🎓 🧢 ⛑ 💄 💍 💼 🌂 ☂"),

            Category("emoji.symbols", "❤",
                "❤ 🧡 💛 💚 💙 💜 🖤 🤍 🤎 💔 ❣ 💕 💞 💓 💗 💖 💘 💝 💟 💯 ✅ ✔ ☑ ❌ ❎ ⭕ 🛑 ⛔ 📛 🚫 ❗ ❕ " +
                "❓ ❔ ‼ ⁉ ⚠ 🚸 🔞 📵 🚭 💢 ♨ 💤 🌀 ♻ 🔰 🔱 ⚜ ☮ ✝ ☪ 🕉 ☸ ✡ 🔯 🕎 ☯ ☦ 🛐 ⛎ ♈ ♉ ♊ " +
                "♋ ♌ ♍ ♎ ♏ ♐ ♑ ♒ ♓ ⚛ ☢ ☣ 📴 📳 🆚 🅰 🅱 🆎 🆑 🅾 🆘 🆖 🆗 🆙 🆒 🆕 🆓 ℹ 🔟 🔢 ▶ ⏸ " +
                "⏯ ⏹ ⏺ ⏭ ⏮ ⏩ ⏪ ⏫ ⏬ ◀ 🔼 🔽 ➡ ⬅ ⬆ ⬇ ↗ ↘ ↙ ↖ ↕ ↔ 🔄 🔀 🔁 🔂 🎵 🎶 ➕ ➖ ➗ ✖ " +
                "♾ 💲 💱 ™ 🔘 🔴 🟠 🟡 🟢 🔵 🟣 ⚫ ⚪ 🟤 🔺 🔻 🔸 🔹 🔶 🔷 🔳 🔲 ⬛ ⬜ 🔈 🔇 🔉 🔊 🔔 🔕 📣 📢 " +
                "💬 💭 🗯 ♠ ♣ ♥ ♦ 🃏 🎴 🀄 ♿ 🅿 🚹 🚺 🚼 🚻 🚮 🎦 📶 🏧 🚾 🌐 💠 Ⓜ")
        };

        private static EmojiCategory Category(string nameKey, string icon, string emojis) =>
            new(nameKey, Present(icon), emojis.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Present).ToArray());

        private static string Present(string emoji)
        {
            var rune = Rune.GetRuneAt(emoji, 0);
            return rune.Value < 0x1F300 && !ColorByDefault.Contains(rune.Value) ? emoji + "\uFE0F" : emoji;
        }

        private static HashSet<int> Ranges(params (int First, int Last)[] ranges) =>
            ranges.SelectMany(range => Enumerable.Range(range.First, range.Last - range.First + 1)).ToHashSet();
    }
}
