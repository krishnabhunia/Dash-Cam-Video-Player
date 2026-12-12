# What's implemented

## Finding the recordings
- Finds the Qubo dashcam folder by itself (a QUBO folder on any drive), or you choose it. The folder above it works too.
- A start screen the first time, and whenever the folder cannot be found, says what is on the card.
- Reads normal recordings (Rec) and emergency recordings (Emergency), front and rear.
- Puts clips in order by the start time in each file's name, not by the file date.
- Days are the local date of each clip. Days recorded before the camera clock was set are set aside as odd dates.
- Playing and saving only read the card. Nothing on it is changed or moved, and nothing is deleted except in the Delete from card window.

## Watching
- A calendar where days with recordings are outlined, and a dot marks days with a saved video.
- Go to time: type 13:47 or 1347 and the video jumps there.
- Clips play one after another by themselves, as one continuous recording.
- Emergency clips play in their place inside the drive, with an orange mark and their own buttons.
- Front and Rear switch at the same moment of the drive.
- Both shows the front and the rear camera together, for normal recordings and for emergency clips. The rear picture is kept in step with the front one.
- Two layouts for Both: two equal halves, or one large picture with the other small in a corner. Layout and Swap buttons change them in the player.
- A minute with no rear recording says so in the rear picture while the front goes on.
- Sound buttons: Front, Rear and Mute. Only one camera is heard at a time.
- Full screen with the Full screen button, F11 or a double-click on the video. Esc leaves it.
- In full screen, moving the mouse brings a bar with the date, time and trip, and a bar with the timeline and a few buttons. They hide again after a few seconds.
- While the mouse is still, full screen shows a small clock and a thin progress line with the emergency marks, or nothing at all.
- Trips are found from breaks in the recording. The break length is set in Settings.
- A timeline of the day shows trips, emergency clips and the moment on screen. Click or drag to jump.
- Previous trip, Next trip, Next emergency, Back 10 s and Forward 10 s.
- Speed of 1×, 2×, 4× and 8×.
- Full picture, or the camera's small preview copies for a slower computer.
- Keys: Space, Left, Right, Up, Down, F front, R rear, B both, L layout, S swap, A sound front or rear, M mute, N next trip, E next emergency, F11 full screen and Esc.
- Says so over the video where the camera skipped frames, where a clip could not be played and where there is no rear recording.
- Save a picture of the moment on screen. With Both it saves one picture per camera.

## Saving as one file
- Save this trip, this day, a stretch of time or several days, with one file per camera.
- Emergency clips kept in their place, saved as separate files, or saved on their own.
- Full quality joins the clips as they are. Compact makes a smaller 1080p video. Preview joins the small front copies.
- A chapter for each trip and each emergency clip, so a video player can jump between them.
- A footage report next to the videos lists every place where the camera recorded no picture.
- The file names and size are shown before saving starts, with the free space on the drive.
- Saving runs in a bar at the bottom while you keep watching, and can be cancelled.
- An existing video is never replaced, and an unfinished file is removed.

## Deleting from the card
- Delete from card is the one window that deletes. It opens from the top of the main window, or from Delete from this day in the day panel.
- A list of every day on the card, newest first, with clips, trips, sizes and pictures. A day opens to tick single trips.
- Quick picks tick rows for you: older than a number of days, keep only the newest days, free up a number of GB oldest first, already saved as one file, and odd dates.
- What may be deleted: normal recordings, emergency clips, event pictures, parking recordings and timelapse pictures, for the front camera, the rear camera and the small preview copies.
- Emergency clips are kept unless you tick them, even inside a ticked day.
- Trips that are saved as one file for every camera are marked.
- Play beside a day shows it in the player, so you can look before you delete.
- A check step says what will go and what is kept. Its Delete button works only after you tick that it cannot be undone.
- The files can be copied to the computer first. A file is deleted only after its copy is complete.
- Deleting can be stopped. A list of what was deleted, and of what was not and why, is saved next to the saved videos.
- The camera's own files and all folders are never deleted. Deleting waits while a video is being saved.
- Says so when the card refuses changes, when some files stayed, or when the card was taken out.

## Settings and look
- Dashcam folder and save folder.
- What the player starts with (Front, Rear or Both), picture, trip break, what happens at the end of a trip, sound and odd dates.
- Both cameras: the layout, which camera is on the left or large, and which camera is heard.
- Full screen: what stays while the mouse is still, and after how many seconds the controls hide.
- What the Save window starts with: quality, emergency clips, chapters and report.
- Light and Dark colours, and three text sizes.
- The main window can be resized and remembers its size and place.

## Updates
- The version is shown at the top of the main window and in Settings.
- The app looks for a newer version at every start. An "Update to vx.y.z" button appears at the top right only when one exists.
- Updating and downgrading share one window, "Update or downgrade". It opens from the "Update to vx.y.z" button and from Update or downgrade… in Settings.
- The window shows one list, newest first: the new versions on top, the current version in its place, the old versions below. Nothing folds and there are no headings.
- Every line has two tags: New, Current or Old, and Release or Beta. The newest release also says Latest.
- The current version's line is light yellow. It stays whatever the filter.
- Three filters work on the whole list, each with the number of versions behind it: All, Release and Beta.
- "What's changed" is one button at the bottom left. It opens the release notes of the selected line on GitHub, and the selected version is shown beside it.
- The current version's line can be selected to read its notes; the main button then reads "Current version" and is off.
- A version's line is 36 high, so about nine fit at once; the text keeps its size.
- One button follows the selected version: "Update to vx.y.z" for a newer one, "Downgrade to vx.y.z" (in a second colour) for an older one. An older version is never selected for you.
- A release installs straight away, a beta asks once more first, and a downgrade always asks first, keeps a copy of the settings and pauses updates until Resume updates.
- Optional automatic background updates, and optional beta versions at start-up.
- An Info window shows this list, what is new, the build details and how the app works.
