package app.reelshelf.android

import java.io.File

/** Files elsewhere in the repository that the app must agree with. */
object RepoFiles {
    val root: File = File(System.getProperty("reelshelf.repoRoot") ?: "../../..").canonicalFile

    fun read(path: String): String {
        val file = File(root, path)
        check(file.isFile) {
            "$path is missing. Run 'bun install --frozen-lockfile' at the repository root for files under node_modules."
        }
        return file.readText()
    }
}
