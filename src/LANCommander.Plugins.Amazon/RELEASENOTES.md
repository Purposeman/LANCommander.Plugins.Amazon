### 0.1.3

- A Platform setting names the platform imported games are for, by default "PC (Microsoft Windows)" as LANCommander's metadata calls it, the same as LCX Packer and the GOG fork write. Before, games were added to a platform called "Windows".

### 0.1.2

- The import report is a file at the root of the game's folder, `Amazon-import.txt`, instead of the game's notes. A setting chooses file, notes or both.
- Updating a game keeps the notes it has on the server, when the report goes to a file.
- The compression setting says what Fast and Best are: zlib level 1 and 6, about 7-Zip's mx=1 and mx=5.

### 0.1.1

- Packaging is several times faster: games are compressed with Fast by default (a setting: Fast, Best, None), and the archive inside the package is no longer compressed a second time.

### 0.1.0

- Link Amazon Games accounts by signing in on Amazon and pasting the address you land on.
- Browse the library, see which games are imported and which have a newer version on Amazon.
- Import in the background: only the files the game needs are downloaded and checked, `fuel.json` becomes the play action, registry values and setup steps become scripts, and the import report goes into the game's notes.
- Link a Runtime Pack in the settings to leave DirectX, Visual C++ and the like to it.
