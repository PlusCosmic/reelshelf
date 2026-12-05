package app.reelshelf.core.auth

/** The sign-ins Reelshelf takes, in the order the sign-in screen shows them. */
enum class AuthProvider(val key: String, val displayName: String) {
    Discord("discord", "Discord"),
    Twitch("twitch", "Twitch"),
    Google("google", "Google"),
    Apple("apple", "Apple");

    companion object {
        fun fromKey(key: String?): AuthProvider? = entries.firstOrNull { it.key == key?.trim()?.lowercase() }
    }
}
