import { useMediaQuery } from "@mantine/hooks";

// The theme's "sm" breakpoint (768px), as set in App.tsx.
const useIsMobile = () => useMediaQuery("(max-width: 48em)");

export default useIsMobile;
