All commits by ChatGPT only in this folder.

# Qubo Player for Windows

[Download the Windows x64 package](downloads/Qubo_Player_1.0.0.zip). SHA-256 `f7cc9300ef7ae0a879418505e716bbfd6f87533d3551a39e91f4c55f6d13482e`.

Qubo Player v1.0.0 implements the approved D-r1 viewer. It reads the dashcam card locally. It uses the Unix timestamp in each Qubo filename and the MP4 video track duration to place footage on an India-time calendar.

## Watch a recording

1. Extract the entire Windows ZIP. Run the versioned executable in `portable/` or use the installer in `windows-x64/`. Keep both folders together during installation.
2. Choose the dashcam recording folder. Select a date and a session, or enter a time in IST.
3. Press Play. Use **Front**, **Rear**, or **Side by side** to watch the same moment from either camera. The two-camera layout runs on one video and audio clock.

The player buffers ahead from the original files. No saved merge is required for viewing. After the initial buffer, adjacent recordings share a continuous media timeline. Playback speed depends on the CPU and card read speed. When neither camera recorded, the recording clock jumps to the next available time. When just one camera is missing in paired view, its pane displays a placeholder. Paired audio uses the front recording when it has audio, then the rear.

## Save a date

Choose **Save day as MP4**, select a camera layout, and choose a filename outside the recordings folder. The export uses all available footage for that India-local date, even if you started watching halfway through a session. It includes emergency clips, excludes previews, counts overlaps once, and trims clips that cross midnight to the selected date. It creates one H.264/AAC MP4. Cancelling an export preserves existing files.

The app stores its index, folder preference and WebView2 profile in the current user's local application data. Update checks contact the project's GitHub releases. Recordings are processed on this computer.

[Windows build instructions and background checks](release/README.md)
