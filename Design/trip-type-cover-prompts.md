# Trip-purpose covers and optimized runtime assets

Six illustrations generated with the built-in image_gen tool. Existing city and mountain images are style references only.

## Prompt set

Shared prompt:

Use case: illustration-story. Asset type: full-bleed trip tile and trip details cover, landscape 1536x1024 (3:2).
The supplied images are STYLE REFERENCES ONLY. Match their clean flat travel illustration language: simple geometric silhouettes, layered flat shapes, restrained gradients, soft pastel blues with restrained coral and warm yellow accents, crisp clean edges, no outlines, no photorealism, no paper texture, no 3D.
Composition: one continuous finished illustration, balanced central crop suitable for wide mobile cards. Keep lower central area relatively simple because UI text overlays it. Similar visual density and scale to the references, immediately legible at thumbnail size.
Constraints: no people, no typography, no text, no watermark, no frame, no collage.

- winter_sports.png: An alpine ski holiday: wide groomed snowy slope, layered blue snow-covered mountain peaks and pine trees, a small chairlift in the middle distance, a pair of skis and ski poles planted in the foreground to one side. Pale blue sky, crisp winter light. No people.
- wellness_retreat.png: A peaceful indoor spa with a steaming thermal pool, pale stone tiles, folded towels, two simple loungers and a small potted plant. Soft blue water, gentle warm lighting, calm spacious architecture. Interior only, no exterior scenery or seasonal cues.
- family_trip.png: Family travel told through luggage: two adult rolling suitcases and two smaller children's bags with a small plush bear sitting beside one bag, inside a bright welcoming train station lounge. Abstract blue window panels without identifiable outside scenery, uncluttered pale background. No people, no readable signage, no seasonal cues.
- romantic_escape.png: A quiet romantic evening indoors: an intimate table for two with a small candle and simple vase of flowers, two elegant chairs, soft warm hanging lights, curved architectural forms and dark blue abstract windows. Tasteful travel illustration, no hearts, no words, no people, no identifiable outdoor scenery or seasonal cues.
- festival_event.png: A music event inside a spacious concert venue: an empty stage with simple speakers and a microphone stand, overhead truss and softly glowing blue, coral and warm yellow stage lights. Festive yet uncluttered. No crowd, no people, no words, no identifiable destination or outdoor seasonal cues.
- celebration.png: A small elegant indoor celebration: a beautifully laid table with a simple cake, a few balloons, gentle overhead garlands and warm pendant lights, with blue and coral accents. Generic celebration, no numbers, no wedding-specific objects, no people, no words, no visible outdoor scenery or seasonal cues.

## Runtime assets

PNG masters in Resources/Images/Covers remain editable source material and are excluded from the app image items. The app uses JPEG derivatives (4:4:4 chroma, FFmpeg q:v 3): 1200×800 for details and 720×480 for trip tiles, with resizing disabled in MAUI to preserve these bounds. Run Tools/Covers/Build-CoverAssets.ps1 after updating a PNG master; FFmpeg must be on PATH, or supply -FfmpegPath. JPEGs and thumbnails are checked in, so building the app does not require FFmpeg.

The six new covers have a combined 3 MB runtime budget including their thumbnails. Thumbnail dimensions contain 78% fewer pixels than the original 1536×1024 images. This bounds bitmap storage at roughly 1.32 MiB for a full 32-bit thumbnail versus 6 MiB for the original, before platform-specific decoding and cache behaviour. This is a pixel-memory comparison, not a measured frame-rate improvement.

The existing 18 PNG covers occupied 16.31 MB compressed inside the Android APK before optimization. Final package sizes must be measured after the build; the PNG masters must not appear in the APK.

## Measured output

The 24 detail JPEGs occupy 2.811 MB and their 24 thumbnails occupy 1.479 MB, for 4.290 MB total. The six new purpose themes, including thumbnails, occupy 0.959 MB, below the 3 MB budget. All 48 JPEGs were decoded and checked for expected dimensions. Both platform builds succeeded. The Android APK contains each of the 48 JPEGs exactly once and contains none of the source cover PNGs; compressed cover entries total 4.290 MB versus 16.31 MB for the previous 18 PNG covers. All 48 generated Windows image resources are present as well. The current Android Debug APK is 25.15 MB; package size depends on build configuration, so the cover-entry comparison is the reliable asset-size comparison.

The TripDetails console regression suite passed 264 checks, including old enum identifiers, seasonal outdoor selection, direct purpose selection without AI, thumbnail refresh notifications and new artwork on existing trips. A sandbox run hit an existing five-second SQLite save timeout; the full suite passed outside the sandbox with that timeout unchanged. No on-device frame-rate benchmark was performed.

## Selection

WinterSports, Wellness, Family, Romantic, FestivalOrEvent and Celebration use the six new covers directly. Except for explicit skiing, these scenes are indoors and have no geographical or seasonal cues. Business retains its existing artwork. These purposes do not require AI classification. Existing trips with these purposes also show the new artwork without a database migration or network request.

Camping and RoadTrip keep the local season rules: a Polish winter trip cannot acquire summer scenery. Other purposes still use destination setting, climate, hemisphere and travel dates. Theme enum members are appended, preserving the old stored integer values. Both detail and thumbnail bindings refresh when trip metadata or a late cover changes.
