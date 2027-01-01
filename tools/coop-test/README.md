# Co-op test

Plays a co-op run of Last Shift by itself: a server, a host and a guest, all on a hidden desktop. There is no window, and it
does not touch the mouse or the keyboard.

It needs a copy of SPT with Fika, Last Shift and two profiles named CoopHost and CoopGuest. It refuses to start while the
game or the copy's server is running.

```
dotnet build Robot -c Release
dotnet build Runner -c Release
copy Robot\bin\Release\LastShift.Robot.dll <copy>\BepInEx\plugins\LastShift.Robot\
Runner\bin\Release\CoopTest.exe <copy> [most minutes]
```

* **Robot** is a plugin for the game that plays and checks. It does nothing unless the runner started the game.
* **Runner** starts everything, waits, compares both profiles' own belongings with before, puts the profiles back and writes
  a summary. Events, errors, logs and pictures are in `<copy>\TestResults\<time>`.

The robot starts the raid in code. So the map button, the lobby and the other menus still need a look by a person.
