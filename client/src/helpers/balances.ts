import { IBalanceResponse } from "~/models/balance";
import { toDateString } from "./datetime";

/**
 * Filters a collection of balance entries by a specified date range.
 *
 * @param balances - A list of balance entries
 * @param startDate - The start date of the range
 * @param endDate - The end date of the range
 * @returns A new array of balance entries within the specified range
 */
export const filterBalancesByDateRange = (
  balances: IBalanceResponse[],
  startDate: Date,
  endDate: Date,
): IBalanceResponse[] => {
  const start = toDateString(startDate);
  const end = toDateString(endDate);
  return balances.filter(({ date }) => date >= start && date <= end);
};
