# pl_mpeg

`Runtime/Video/MpegBits.cs`, `MpegFile.cs`, `MpegVideo.cs`, `MpegAudio.cs` and `MpegTables.cs` are a C# port of
[pl_mpeg](https://github.com/phoboslab/pl_mpeg) by Dominic Szablewski (MIT, `PL_MPEG-LICENSE.txt`; the notice goes with a game,
`Content/Licenses`), from the `pl_mpeg.h` with SHA-256 `3a8cb30c83c2a1147719c30fe0c8b93da2987aa43140077c575b39aaa75fc2c9`. Its video
part names the Java MPEG-1 Video Decoder and Player by Zoltan Korandi as its model, its sound part kjmp2 by Martin J. Fiedler.
No binary of it is used.

What differs: the streams in a file are found by looking at its packets, not in the system header; seeking halves the file down
instead of estimating; pictures that lean on two others are left out after a seek until both are there; the last picture is shown
whatever came before it; blocks and motion that point outside the picture are left out; samples come out as 16 bit.
