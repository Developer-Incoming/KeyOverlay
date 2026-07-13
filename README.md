
# KeyOverlay
 A simple key overlay.
 
Edit `config.ini` to set your keymap.
[4k config.ini](https://github.com/Developer-Incoming/KeyOverlay/blob/main/config.ini)
[7k config.ini](https://gist.github.com/Developer-Incoming/3192904ee4760b140d7b0c1d89e2383c)

# [Download Link](https://github.com/developer-incoming/KeyOverlay/releases)

# config.ini properties
### General

height - Used to set the height of the window.

keySize - Changes the size of the key (excluding border).

keyFadeTime - Adjusts the fading time after releasing the key.

barSpeed - Adjusts the speed at which the bars travel upwards.

backgroundColor - Changes the color of the background.

margin - Adjusts the margin of the keys from the sides.

outlineThickness - Changes the thickness of a square border.

fading - yes/no - Adds/removes the fading effect on top.

counter - yes/no - Adds a keycounter beneath each key that counts total clicks in a session.

globalCounter - yes/no - Adds a global keycounter beneath that counts total clicks in all sessions.

showStatsText - yes/no - Shows KPS, session and global total key presses.

showBarTime - yes/no - Shows each bar hold time in ms.

fps - Sets the target FPS for the program to run.

### Keys
key1, key2 ... - Keys the program should use (UPPERCASE), for numbers and symbols [please refer to this table](https://www.sfml-dev.org/documentation/2.5.1/classsf_1_1Keyboard.php#acb4cacd7cc5802dec45724cf3314a142), for mouse buttons add m before the [mouse button options](https://www.sfml-dev.org/documentation/2.5.1/classsf_1_1Mouse.php#a4fb128be433f9aafe66bc0c605daaa90) ex. mLeft mRight. If you want more keys just add more fields.

### Display
key1, key2, ... - If the name of the key you are using is too large, or you would like to use a different symbol, you can use this property to override the original key name that is going to be displayed.

### Colors
key1, key2, ... - Use a custom color for the key instead of white.

### Size
key1, key2, ... - Use a custom width (whole number / integer i.e. 1, 2, 3, ...) for the key

# Preview
![](https://imgur.com/JJOrZUt.gif)
_~~yeah i'm not good at 7k but this should give a good idea of the features~~_
