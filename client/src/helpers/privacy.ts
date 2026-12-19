import { convertNumberToCurrency, SignDisplay } from "./currency";

export const privacyModeStorageKey = "budgetBoardPrivacyMode";
// Shown instead of amounts while privacy mode is on.
export const maskedAmountText = "••••";

export const formatSensitiveAmount = (
  amount: number,
  decimalPlaces: number,
  currency: string,
  signDisplay: SignDisplay,
  locale: string,
  isPrivacyModeEnabled: boolean,
): string => {
  if (isPrivacyModeEnabled) {
    return maskedAmountText;
  }

  return convertNumberToCurrency(
    amount,
    decimalPlaces,
    currency,
    signDisplay,
    locale,
  );
};

export const formatSensitiveText = (
  text: string,
  isPrivacyModeEnabled: boolean,
): string => {
  if (isPrivacyModeEnabled) {
    return maskedAmountText;
  }

  return text;
};

// Browsers can block localStorage, which makes using it throw. Privacy mode
// then still works, but isn't remembered.
export const getStoredPrivacyMode = (): boolean => {
  if (typeof window === "undefined") {
    return false;
  }

  try {
    return window.localStorage.getItem(privacyModeStorageKey) === "true";
  } catch {
    return false;
  }
};

export const storePrivacyMode = (enabled: boolean): void => {
  if (typeof window === "undefined") {
    return;
  }

  try {
    window.localStorage.setItem(privacyModeStorageKey, String(enabled));
  } catch {
    return;
  }
};
