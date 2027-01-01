/*
 * The drawings below the shelf. They take the page's colours: --ink for lines, --wash for shade, --sheet for
 * paper and --gold for the one bright spot in each.
 */

export function FolderDrawing() {
  return (
    <svg
      viewBox="0 0 128 112"
      fill="none"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
    >
      {/* back board */}
      <path
        d="M18 98 L10.6 46.4 Q10 42.4 14 41.9 L101.6 38.6 Q105.6 38.3 106 42.3 L108 92 Z"
        fill="var(--wash)"
        stroke="var(--ink)"
        strokeWidth="2.3"
      />

      {/* rear still */}
      <g transform="translate(23.5 25) rotate(-11)">
        <rect
          width="42"
          height="52"
          rx="2.6"
          fill="var(--sheet)"
          stroke="var(--ink)"
          strokeWidth="2.3"
        />
        <path
          d="M0 8.6 V2.6 Q0 0 2.6 0 H39.4 Q42 0 42 2.6 V8.6 Z"
          fill="var(--ink)"
        />
        <path
          d="M5.4 4.5h2.6M12.5 4.5h2.6M19.6 4.5h2.6M26.7 4.5h2.6M33.8 4.5h2.6"
          stroke="var(--sheet)"
          strokeWidth="3"
          strokeLinecap="butt"
        />
        <rect
          x="4.6"
          y="12.6"
          width="32.8"
          height="32"
          rx="1"
          fill="var(--wash)"
          stroke="var(--ink)"
          strokeWidth="1.4"
        />
        <path
          d="M12.4 16.4 L15.8 22.4 L14.2 22.2 L17.4 28 L15.6 27.7 L18.8 34 L13.4 33.3 V44 H11.4 V33.3 L6 34 L9.2 27.7 L7.4 28 L10.6 22.2 L9 22.4 Z"
          fill="var(--ink)"
        />
      </g>

      {/* front still, with the mountains */}
      <g transform="translate(55.5 13.6) rotate(8)">
        <rect
          width="47"
          height="56"
          rx="2.6"
          fill="var(--sheet)"
          stroke="var(--ink)"
          strokeWidth="2.3"
        />
        <path
          d="M0 8.8 V2.6 Q0 0 2.6 0 H44.4 Q47 0 47 2.6 V8.8 Z"
          fill="var(--ink)"
        />
        <path
          d="M5.2 4.6h2.8M13.6 4.6h2.8M22 4.6h2.8M30.4 4.6h2.8M38.8 4.6h2.8"
          stroke="var(--sheet)"
          strokeWidth="3.2"
          strokeLinecap="butt"
        />
        <circle cx="34.6" cy="19.6" r="4" fill="var(--gold)" />
        <path
          d="M4.8 35 L18.4 17.4 L27 28.8 L31.4 24.6 L42.2 35.6 V42 H4.8 Z"
          fill="var(--wash)"
        />
        <path
          d="M12.7 24.8 L18.4 17.4 L23.7 24.4 L20.7 26.6 L18.2 24 L15.5 26.8 Z"
          fill="var(--sheet)"
        />
        <path
          d="M4.8 35 L18.4 17.4 L27 28.8 L31.4 24.6 L42.2 35.6 M12.7 24.8 L15.5 26.8 L18.2 24 L20.7 26.6 L23.7 24.4"
          stroke="var(--ink)"
          strokeWidth="1.4"
        />
        <path
          d="M22 29.4l3 4.1M18.4 29.6l2.8 3.8M32.4 29.2l3.4 4"
          stroke="var(--ink)"
          strokeWidth="1.4"
        />
        <path
          d="M4.8 38.4 Q13 34 22 37.4 T42.2 37.4 V42 H4.8 Z"
          fill="var(--ink)"
        />
        <rect
          x="4.8"
          y="12.8"
          width="37.4"
          height="29.4"
          rx="1"
          stroke="var(--ink)"
          strokeWidth="1.4"
        />
      </g>

      {/* front board with its tab, tipped open */}
      <path
        d="M21.4 100.4 Q18 100.6 17.8 97.2 L18.6 62.8 Q18.8 59 22.6 58.8 L46.2 57.4 Q48.6 57.2 50.2 59 L54.8 64.4 Q56.2 66 58.4 65.9 L112.8 62.6 Q117 62.4 116.4 66.5 L111.2 93.2 Q110.6 96.6 107.2 96.8 Z"
        fill="var(--sheet)"
      />
      {/* shaded foot */}
      <path
        d="M21.4 100.4 Q18 100.6 17.8 97.2 L18 91.6 C52 95.4 92 92 113.6 79.6 L111.2 93.2 Q110.6 96.6 107.2 96.8 Z"
        fill="var(--wash)"
      />
      <path
        d="M21.4 100.4 Q18 100.6 17.8 97.2 L18.6 62.8 Q18.8 59 22.6 58.8 L46.2 57.4 Q48.6 57.2 50.2 59 L54.8 64.4 Q56.2 66 58.4 65.9 L112.8 62.6 Q117 62.4 116.4 66.5 L111.2 93.2 Q110.6 96.6 107.2 96.8 Z"
        stroke="var(--ink)"
        strokeWidth="2.3"
      />
      {/* tab rule, folded lip, engraved shade */}
      <path d="M24.6 64.4 L43.6 63.3" stroke="var(--ink)" strokeWidth="1.4" />
      <path
        d="M58.8 71 L97 68.7 M102 68.4 L105.6 68.2"
        stroke="var(--ink)"
        strokeWidth="1.4"
      />
      <path
        d="M110.6 76.8 L105.4 91.6 M105.2 79.8 L100.6 92 M99.6 82.8 L96 92.4 M93.8 85.4 L91.2 92.7 M87.8 87.8 L86.2 93"
        stroke="var(--ink)"
        strokeWidth="1.4"
      />

      {/* glint */}
      <path
        d="M113.6 19.8 Q114.4 25.2 119 26 Q114.4 26.8 113.6 32.2 Q112.8 26.8 108.2 26 Q112.8 25.2 113.6 19.8 Z"
        fill="var(--gold)"
      />
    </svg>
  );
}

export function PaperPlaneDrawing() {
  return (
    <svg
      viewBox="0 0 128 112"
      fill="none"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
    >
      {/* flight path */}
      <path
        d="M9.4 99.2C28 101.5 48 93 47.5 78C47 65 28 63.5 26 76C24 88.5 42 97 55.5 88"
        stroke="var(--ink)"
        strokeWidth="2.3"
        strokeDasharray="0 4.785"
      />
      {/* keel, seen through the centre fold */}
      <path d="M117.5 11L55 53.5L60.5 83L75.5 66.2Z" fill="var(--gold)" />
      <path d="M117.5 11L55 53.5L60.5 83L67 61Z" fill="var(--ink)" />
      {/* wings */}
      <path d="M117.5 11L31 40.5L55 53.5Z" fill="var(--sheet)" />
      <path d="M117.5 11L67 61L95.5 78.5Z" fill="var(--sheet)" />
      <path d="M117.5 11L84.3 71.6L95.5 78.5Z" fill="var(--wash)" />
      {/* engraved detail */}
      <g stroke="var(--ink)" strokeWidth="1.4">
        <path d="M117.5 11L43 47" />
        <path d="M51.9 46.5L68.2 37.7M55.7 48.5L64.3 43.2" />
        <path d="M76.3 60.2L87.9 46.3M80 62.5L86.5 53.5M83.6 64.7L86.6 60.1" />
      </g>
      {/* outlines */}
      <g stroke="var(--ink)" strokeWidth="2.3">
        <path d="M117.5 11L31 40.5L55 53.5Z" />
        <path d="M55 53.5L60.5 83L75.5 66.2" />
        <path d="M60.5 83L67 61" />
        <path d="M117.5 11L67 61L95.5 78.5Z" />
      </g>
      {/* glint */}
      <path
        d="M52 10.5C52.7 16 54 17.3 59.5 18C54 18.7 52.7 20 52 25.5C51.3 20 50 18.7 44.5 18C50 17.3 51.3 16 52 10.5Z"
        fill="var(--gold)"
      />
    </svg>
  );
}

export function TelevisionDrawing() {
  return (
    <svg
      viewBox="0 0 128 112"
      fill="none"
      stroke="var(--ink)"
      strokeWidth="2.3"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
    >
      {/* ground hatching */}
      <path strokeWidth="1.4" d="M12.6 97H17.2M22 97H54.6M36 100.6H66" />
      {/* aerials */}
      <path d="M49 32 37.6 15.2M56 32 69.4 14.4" />
      <circle
        cx="36.6"
        cy="13.6"
        r="2.3"
        fill="var(--sheet)"
        strokeWidth="1.4"
      />
      <circle
        cx="70.6"
        cy="12.9"
        r="2.3"
        fill="var(--sheet)"
        strokeWidth="1.4"
      />
      <path fill="var(--wash)" d="M43.5 36.5C44 28.5 61 27.5 62 35.5Z" />
      {/* feet */}
      <path
        fill="var(--wash)"
        d="M21.5 82 19.8 92.6H24.4L29.5 82ZM59.6 84 62.4 94.6H67L69 84Z"
      />
      {/* cabinet side */}
      <path
        fill="var(--wash)"
        d="M79 33.2 96 37.2Q101.6 38.6 101.6 44.4V75.4Q101.6 80.6 96.6 82.2L79 87Z"
      />
      <path
        strokeWidth="1.4"
        d="M91.4 45.4 96.6 46.4M91.4 49.8 96.6 50.6M91.4 54.2 96.6 54.8M91.4 58.6 96.6 59M90.6 67.4V80.4M93.7 71.4V79.8M96.8 75V78.6"
      />
      {/* cabinet front */}
      <path
        fill="var(--sheet)"
        d="M20 37.2 79 33.2Q86.4 32.8 86.4 40.2V79.8Q86.4 87.4 79 87L20 83.4Q12.4 83 12.4 75.8V44.8Q12.4 37.7 20 37.2Z"
      />
      {/* screen */}
      <path
        fill="var(--wash)"
        d="M26 43.8Q43 41 59.6 41.4 66 41.7 66.6 48.2 67.6 60 66.6 71.8 66 78.4 59.6 78.5 43 78.8 26 76.6 20 75.8 19.4 70 18.4 60 19.4 50.2 20 44.8 26 43.8Z"
      />
      <path
        stroke="var(--sheet)"
        strokeWidth="2.3"
        d="M23.8 59.5Q23.5 54.5 24.2 51 24.7 48.6 27.3 48.1L32 47.4"
      />
      <path
        strokeWidth="1.4"
        d="M63 61.6 59.6 64.7M62.9 66 53 75M62.4 70.8 57.8 75"
      />
      <path
        fill="var(--gold)"
        d="M37.6 52.2Q37.6 50.2 39.4 51.2L52.2 58.6Q53.9 59.7 52.2 60.8L39.4 68.6Q37.6 69.6 37.6 67.6Z"
      />
      {/* controls */}
      <circle
        cx="76.6"
        cy="44.8"
        r="4.4"
        fill="var(--wash)"
        strokeWidth="1.4"
      />
      <circle
        cx="76.6"
        cy="56.4"
        r="4.4"
        fill="var(--wash)"
        strokeWidth="1.4"
      />
      <path
        strokeWidth="1.4"
        d="M76.6 44.8 78.6 42.6M76.6 56.4 74.4 54.6M72.6 66H80.6M72.6 69.8H80.6M72.6 73.6H80.6"
      />
      {/* cord */}
      <path d="M101.6 63.6C111.6 60 119.4 64.6 117 70.8 114.8 76.4 105.4 72 104.8 80.6" />
      {/* gamepad */}
      <g transform="translate(0 -1.6)">
        <path
          fill="var(--sheet)"
          d="M83.6 84.6 102.4 82C107 81.4 109.8 83.6 111.2 87.8L114 94.4C116 99.8 110 102.6 106.8 98.8L103 94.8 86.6 97 83.8 101.8C81.4 106 74.8 104.4 75.6 98.8L76.6 91.6C77 87.4 79.2 85.2 83.6 84.6Z"
        />
        <path
          strokeWidth="1.4"
          d="M85.2 87.4 85.9 92.8M82.8 90.5 88.3 89.7M94 88.7 96.4 88.4"
        />
        <path strokeWidth="3.2" d="M102 90.2H102.01M106.2 86.9H106.21" />
      </g>
      {/* glint */}
      <path
        fill="var(--gold)"
        stroke="none"
        d="M94 16.2Q94.8 21.4 99.6 22.4 94.8 23.4 94 28.6 93.2 23.4 88.4 22.4 93.2 21.4 94 16.2Z"
      />
    </svg>
  );
}

export function ReferenceBookDrawing() {
  return (
    <svg
      viewBox="0 0 128 112"
      fill="none"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
    >
      <g transform="translate(0 -4.4) rotate(-4 64 64)">
        {/* cover boards */}
        <path
          d="M13.4 37.4 Q9.6 37.6 9.3 41.4 L5.8 86.6 Q5.6 90.6 9.6 90.2 C28 87.6 48 89.4 58.6 96.4 Q64 99.4 69.4 96.4 C80 89.4 100 87.6 118.4 90.2 Q122.4 90.6 122.2 86.6 L118.7 41.4 Q118.4 37.6 114.6 37.4 Z"
          fill="var(--wash)"
          stroke="var(--ink)"
          strokeWidth="2.3"
        />

        {/* ribbon, tucked under the pages */}
        <path
          d="M58.4 84 C58.6 95 63.4 99.6 59.4 111.4 L65.8 107.6 L70.6 113 C74.6 101.4 69.6 95 69.8 84 Z"
          fill="var(--gold)"
          stroke="var(--ink)"
          strokeWidth="2.3"
        />

        {/* page block */}
        <path
          d="M17 32.4 C34 27.2 55 29.4 64 39.6 C73 29.4 94 27.2 111 32.4 L115.6 83.6 C98 79.8 74 82.4 64 92.4 C54 82.4 30 79.8 12.4 83.6 Z"
          fill="var(--sheet)"
        />
        {/* shade falling into the gutter */}
        <path
          d="M64 39.6 C68.4 34.6 73.4 32 79 30.6 C74.4 42 72.6 62 73.4 81.4 C69.6 83 66.4 85 64 87.4 Z"
          fill="var(--wash)"
        />
        {/* edges of the pages below */}
        <path
          d="M12.9 78.6 C31 74.8 54 77.4 64 87.4 C74 77.4 97 74.8 115.1 78.6"
          stroke="var(--ink)"
          strokeWidth="1.4"
        />

        {/* left page: a plate and its caption */}
        <path
          d="M22.9 39.4 C32 37.2 42.4 37.4 51.2 40.4 L50.2 59.8 C41.2 56.8 30.8 56.6 21.2 58.8 Z"
          fill="var(--wash)"
          stroke="var(--ink)"
          strokeWidth="1.4"
        />
        <path
          d="M21.4 56.6 L30.2 46.6 L36 52.2 L40.2 48.2 L50.3 57.6 L50.2 59.8 C41.2 56.8 30.8 56.6 21.2 58.8 Z"
          fill="var(--ink)"
        />
        <path
          d="M20.6 65.2 C31 62.8 42 63.4 51.4 66.6 M20 71.2 C27 69.6 34 69.4 40.4 70.4"
          stroke="var(--ink)"
          strokeWidth="1.4"
        />

        {/* right page: entries */}
        <path
          d="M80.4 41.6 C84.4 40.2 88.4 39.4 92.4 39.2"
          stroke="var(--ink)"
          strokeWidth="3.2"
        />
        <path
          d="M80 49 C87 46.6 95 46 102.4 47 M79.8 55 C87 52.6 95 52 102.8 53 M79.8 61 C84.4 59.4 89 58.6 93.6 58.4 M80 69.6 C87.4 67.2 96 66.6 104 67.6"
          stroke="var(--ink)"
          strokeWidth="1.4"
        />

        {/* thumb index */}
        <path
          d="M111.9 42.4 A3.6 3.6 0 0 0 112.55 49.6 Z M113 54.6 A3.6 3.6 0 0 0 113.65 61.8 Z M114.1 66.8 A3.6 3.6 0 0 0 114.75 74 Z"
          fill="var(--ink)"
          stroke="var(--ink)"
          strokeWidth="1"
        />

        {/* engraved shade in the gutter */}
        <path
          d="M67.8 43.4 V49.4 M67.8 53.6 V74.6 M71.4 58.6 V70.6"
          stroke="var(--ink)"
          strokeWidth="1.4"
        />

        {/* page outlines */}
        <path
          d="M17 32.4 C34 27.2 55 29.4 64 39.6 C73 29.4 94 27.2 111 32.4 L115.6 83.6 C98 79.8 74 82.4 64 92.4 C54 82.4 30 79.8 12.4 83.6 Z M64 39.6 V92.4"
          stroke="var(--ink)"
          strokeWidth="2.3"
        />
      </g>

      {/* glint */}
      <path
        d="M63.4 6.4 Q64.4 13.4 70.6 14.6 Q64.4 15.8 63.4 22.8 Q62.4 15.8 56.2 14.6 Q62.4 13.4 63.4 6.4 Z"
        fill="var(--gold)"
      />
    </svg>
  );
}
