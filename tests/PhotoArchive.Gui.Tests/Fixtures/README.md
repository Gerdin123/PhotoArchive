# Playback fixtures

`playback.mp4` and `playback.avi` contain three seconds of generated color patterns and a quiet 330 Hz tone. They contain no recorded people, locations, or personal media. They were generated with FFmpeg 7.1 using `testsrc2=size=192x108:rate=12`, `sine=frequency=330:sample_rate=22050`, `-t 3`, `-af volume=0.01`, `-map_metadata -1`, and `-threads 1`.

MP4 uses H.264 (`libx264 -preset ultrafast -crf 30 -pix_fmt yuv420p`) with AAC audio (`-b:a 32k`) and `-movflags +faststart`. AVI uses MPEG-4 video (`mpeg4 -q:v 8`) and PCM audio (`pcm_s16le`). FFmpeg is a fixture authoring tool; running the tests or the app does not require it.
