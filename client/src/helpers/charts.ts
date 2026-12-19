import {
  hiddenTransactionCategory,
  ITransaction,
  uncategorizedTransactionCategory,
} from "~/models/transaction";
import {
  getRollingTotalSpendingForMonth,
  getTransactionsForMonth,
  RollingTotalSpendingPerDay,
} from "./transactions";
import { getDaysInMonth } from "./datetime";
import { areStringsEqual } from "./utils";
import { getFormattedCategoryValue, getParentCategory } from "./category";
import { ICategory } from "~/models/category";

export const chartColors = [
  "indigo.6",
  "teal.6",
  "orange.6",
  "red.6",
  "yellow.6",
  "lime.6",
  "grape.6",
  "pink.6",
];

/**
 * Builds a dataset showing the cumulative spending trend for the given months.
 *
 * @param months - An array of Date objects representing each month to include.
 * @param transactions - A collection of transaction objects containing spending information.
 * @returns An array of objects containing day-by-day spending data across months.
 */
export const buildTransactionChartData = (
  months: Date[],
  transactions: ITransaction[],
  formatDateString: (date: Date) => string,
): any[] => {
  const spendingTrendsChartData: any[] = [];
  months.forEach((month) => {
    const transactionsForMonth = getTransactionsForMonth(transactions, month);

    // If it is the current month, we only want to show the data up to today's date.
    const today = new Date();
    const isThisMonth =
      month.getMonth() === today.getMonth() &&
      month.getFullYear() === today.getFullYear();

    const rollingTotalTransactionsForMonth: RollingTotalSpendingPerDay[] =
      getRollingTotalSpendingForMonth(
        transactionsForMonth,
        isThisMonth
          ? today.getDate()
          : getDaysInMonth(month.getMonth(), month.getFullYear()),
      );

    rollingTotalTransactionsForMonth.forEach(
      (rollingTotalTransaction: RollingTotalSpendingPerDay) => {
        const chartDay = spendingTrendsChartData.find(
          (data) => data.day === rollingTotalTransaction.day,
        );

        // On the very first loop, we need to create the data point.
        if (chartDay == null) {
          const newChartDay: any = {
            day: rollingTotalTransaction.day,
            [formatDateString(month)]: rollingTotalTransaction.amount,
          };
          spendingTrendsChartData.push(newChartDay);
        } else {
          chartDay[formatDateString(month)] = rollingTotalTransaction.amount;
        }
      },
    );
  });
  return spendingTrendsChartData;
};

/**
 * Builds the series for the transaction chart.
 *
 * @param months - An array of Date objects representing each month to include.
 * @returns An array of objects containing the name of the month and the color to use.
 */
export const buildTransactionChartSeries = (
  months: Date[],
  formatDateString: (date: Date) => string,
): { name: string; color: string }[] =>
  months.map((month, i) => ({
    name: formatDateString(month),
    color: chartColors[i % chartColors.length] ?? "gray.6",
  }));

/**
 * Builds chart data for spending categories based on a list of transactions and categories.
 *
 * Iterates through each transaction, determines its formatted category name,
 * and aggregates the transaction amounts by category. The result is an array
 * of objects, each representing a category and the total amount spent in that category.
 *
 * @param transactions - An array of transaction objects to be aggregated.
 * @param categories - An array of category objects used to format and match transaction categories.
 * @returns An array of objects, each containing a `name` (category) and `value` (total amount spent).
 */
export const buildSpendingCategoryChartData = (
  transactions: ITransaction[],
  categories: ICategory[],
) => {
  const filteredTransactions = transactions.filter(
    (transaction) =>
      !areStringsEqual(transaction.category ?? "", hiddenTransactionCategory),
  );

  const totalsMap = new Map<string, number>();

  filteredTransactions.forEach((transaction) => {
    const formattedTransactionCategory = getFormattedCategoryValue(
      transaction.category ?? "",
      categories,
    );
    totalsMap.set(
      formattedTransactionCategory,
      (totalsMap.get(formattedTransactionCategory) ?? 0) +
        transaction.amount * -1,
    );
  });

  return Array.from(totalsMap.entries()).map(([name, value], i) => ({
    name,
    value,
    color: chartColors[i % chartColors.length] ?? "gray.6",
  }));
};

/**
 * Builds subcategory-level chart data for the outer ring of a two-ring pie chart.
 * Entries are ordered to align with the inner ring (grouped by parent).
 * Color shades are derived from the parent's color family.
 */
export const buildSpendingSubcategoryChartData = (
  transactions: ITransaction[],
  categories: ICategory[],
  innerChartData: { name: string; color: string }[],
): any[] => {
  const filteredTransactions = transactions.filter(
    (transaction) =>
      !areStringsEqual(transaction.category ?? "", hiddenTransactionCategory),
  );

  const subMap = new Map<
    string,
    { name: string; value: number; parent: string }
  >();

  filteredTransactions.forEach((transaction) => {
    const parentName = getFormattedCategoryValue(
      transaction.category ?? "",
      categories,
    );
    // Spending without a subcategory gets its own slice, named after the
    // parent.
    const subName = transaction.subcategory
      ? getFormattedCategoryValue(transaction.subcategory, categories)
      : parentName;
    const key = `${parentName}::${subName}`;
    const existing = subMap.get(key);
    if (existing) {
      existing.value += transaction.amount * -1;
    } else {
      subMap.set(key, {
        name: subName,
        value: transaction.amount * -1,
        parent: parentName,
      });
    }
  });

  // Alternates light and dark shades, so neighbouring slices look different.
  const shadeSteps = [4, 7, 3, 8, 2, 9, 5];
  const result: any[] = [];

  innerChartData.forEach((parent) => {
    const colorFamily = parent.color.split(".")[0] ?? "gray";
    const subs = [...subMap.values()].filter((s) => s.parent === parent.name);
    subs.forEach((sub, i) => {
      const shade =
        subs.length === 1 ? 6 : (shadeSteps[i % shadeSteps.length] ?? 6);
      result.push({
        name: sub.name,
        value: sub.value,
        color: `${colorFamily}.${shade}`,
        parent: sub.parent,
      });
    });
  });

  return result;
};

export type FlowType = "income" | "expense" | "surplus" | "deficit";

export interface FlowsChartNode {
  name: string;
  color?: string;
  flowType?: FlowType;
  parentName?: string;
  transactionCount?: number;
  /** The part of this node's flow that is still expected, not yet paid. */
  expectedAmount?: number;
  [key: string]: unknown;
}

export interface FlowsChartLink {
  source: number;
  target: number;
  value: number;
  transactionCount?: number;
  flowType?: FlowType;
  /** True for the part of a flow that comes from expected transactions. */
  isExpected?: boolean;
  [key: string]: unknown;
}

export interface FlowsChartData {
  nodes: FlowsChartNode[];
  links: FlowsChartLink[];
  totalIncome: number;
  totalSpending: number;
}

/** A budget's rollover balance carried into the charted period. */
export interface FlowsRolloverItem {
  name: string;
  /** Positive for unspent money carried in, negative for a deficit. */
  amount: number;
}

/** A recurring transaction still expected in the charted period. */
export interface FlowsExpectedItem {
  amount: number;
  category: string | null;
  subcategory: string | null;
}

interface FlowsChartLabels {
  cashAvailable: string;
  rollover: string;
  surplus: string;
  deficit: string;
  total: string;
  income: string;
  expense: string;
  uncategorized: string;
}

/**
 * Builds an aggregated income-to-expense flow for the selected transactions.
 * The cash node is an accounting bridge and does not imply direct funding provenance.
 * Expected transactions are added to their categories as separate links marked
 * isExpected, the way budgets add them as a separate projected section.
 */
export const buildFlowsChartData = (
  transactions: ITransaction[],
  categories: ICategory[],
  labels: FlowsChartLabels,
  rollovers: FlowsRolloverItem[] = [],
  expected: FlowsExpectedItem[] = [],
): FlowsChartData => {
  const nodeNames: string[] = [];
  const nodeIndexes = new Map<string, number>();
  const links = new Map<
    string,
    {
      source: string;
      target: string;
      value: number;
      transactionCount: number;
      flowType?: FlowType;
      isExpected: boolean;
    }
  >();
  // The chart's columns: 0 income subcategories, 1 income categories, 2 cash
  // available, 3 expense categories, 4 expense subcategories.
  const nodeLayers = new Map<string, number>();
  const nodeGroups = new Map<string, string>();
  const nodeMetadata = new Map<
    string,
    {
      flowType?: FlowType;
      parentName?: string;
      transactionCount?: number;
      expectedAmount?: number;
    }
  >();
  const transferCategoryName =
    categories.find(
      (category) =>
        category.parent === "" && areStringsEqual(category.value, "Transfer"),
    )?.value ?? "Transfer";
  let incomeTotal = 0;
  let expenseTotal = 0;
  const transferChildNets = new Map<string, number>();
  const transferChildCounts = new Map<string, number>();
  const categoryFlowNets = new Map<
    string,
    {
      parentName: string;
      leafNets: Map<string, number>;
      leafCounts: Map<string, number>;
      leafExpected: Map<string, number>;
    }
  >();

  const addNode = (name: string): string => {
    if (!nodeIndexes.has(name)) {
      nodeIndexes.set(name, nodeNames.length);
      nodeNames.push(name);
    }
    return name;
  };

  const addLink = (
    source: string,
    target: string,
    value: number,
    transactionCount = 0,
    flowType?: FlowType,
    isExpected = false,
  ) => {
    if (source === target || value <= 0) {
      return;
    }

    addNode(source);
    addNode(target);
    const key = `${source}\u0000${target}\u0000${isExpected ? "expected" : "actual"}`;
    const existing = links.get(key);
    if (existing) {
      existing.value += value;
      existing.transactionCount += transactionCount;
    } else {
      links.set(key, {
        source,
        target,
        value,
        transactionCount,
        flowType,
        isExpected,
      });
    }
  };

  const markNode = (
    name: string,
    layer: number,
    group?: string,
    metadata?: {
      flowType?: FlowType;
      parentName?: string;
      transactionCount?: number;
      expectedAmount?: number;
    },
  ) => {
    addNode(name);
    nodeLayers.set(name, layer);
    nodeGroups.set(name, group ?? name);
    if (metadata) {
      const existing = nodeMetadata.get(name) ?? {};
      const transactionCount =
        metadata.transactionCount !== undefined
          ? (existing.transactionCount ?? 0) + metadata.transactionCount
          : existing.transactionCount;
      const expectedAmount =
        metadata.expectedAmount !== undefined
          ? (existing.expectedAmount ?? 0) + metadata.expectedAmount
          : existing.expectedAmount;

      nodeMetadata.set(name, {
        ...existing,
        ...metadata,
        transactionCount,
        expectedAmount,
      });
    }
  };

  const getCategoryFlow = (parentName: string) => {
    const categoryFlow = categoryFlowNets.get(parentName) ?? {
      parentName,
      leafNets: new Map<string, number>(),
      leafCounts: new Map<string, number>(),
      leafExpected: new Map<string, number>(),
    };
    categoryFlowNets.set(parentName, categoryFlow);
    return categoryFlow;
  };

  // Resolves the names a transaction or expected transaction is charted under.
  const resolveFlowNames = (
    category: string | null,
    subcategory: string | null,
  ) => {
    const rawCategoryName = getFormattedCategoryValue(
      category ?? "",
      categories,
    );
    const rawSubcategoryName = subcategory
      ? getFormattedCategoryValue(subcategory, categories)
      : rawCategoryName;
    const rawParentName =
      getParentCategory(rawCategoryName, categories) || rawCategoryName;
    const categoryName = areStringsEqual(
      rawCategoryName,
      uncategorizedTransactionCategory,
    )
      ? labels.uncategorized
      : rawCategoryName;
    const subcategoryName = areStringsEqual(
      rawSubcategoryName,
      uncategorizedTransactionCategory,
    )
      ? labels.uncategorized
      : rawSubcategoryName;
    const parentName = areStringsEqual(
      rawParentName,
      uncategorizedTransactionCategory,
    )
      ? labels.uncategorized
      : rawParentName;
    const isTransfer =
      areStringsEqual(rawCategoryName, transferCategoryName) ||
      areStringsEqual(rawParentName, transferCategoryName) ||
      areStringsEqual(
        getParentCategory(rawSubcategoryName, categories),
        transferCategoryName,
      );
    // Transactions filed directly under a top-level category need a node of
    // their own, so they get a name that differs from the category's.
    const leafName = subcategory
      ? subcategoryName
      : rawCategoryName === rawParentName
        ? `${categoryName} (${labels.total})`
        : categoryName;

    return { categoryName, subcategoryName, parentName, isTransfer, leafName };
  };

  transactions.forEach((transaction) => {
    if (
      transaction.deleted !== null ||
      areStringsEqual(transaction.category ?? "", hiddenTransactionCategory)
    ) {
      return;
    }

    const { categoryName, subcategoryName, parentName, isTransfer, leafName } =
      resolveFlowNames(transaction.category, transaction.subcategory);

    if (isTransfer) {
      const transferChildName = transaction.subcategory
        ? subcategoryName
        : categoryName;
      transferChildNets.set(
        transferChildName,
        (transferChildNets.get(transferChildName) ?? 0) + transaction.amount,
      );
      transferChildCounts.set(
        transferChildName,
        (transferChildCounts.get(transferChildName) ?? 0) + 1,
      );
      return;
    }
    if (transaction.amount === 0) {
      return;
    }

    const categoryFlow = getCategoryFlow(parentName);
    categoryFlow.leafNets.set(
      leafName,
      (categoryFlow.leafNets.get(leafName) ?? 0) + transaction.amount,
    );
    categoryFlow.leafCounts.set(
      leafName,
      (categoryFlow.leafCounts.get(leafName) ?? 0) + 1,
    );
  });

  // Expected transactions join the category they will be filed under. Transfers
  // are left out, as they only move money between accounts.
  expected.forEach((item) => {
    if (
      item.amount === 0 ||
      areStringsEqual(item.category ?? "", hiddenTransactionCategory)
    ) {
      return;
    }

    const { parentName, isTransfer, leafName } = resolveFlowNames(
      item.category,
      item.subcategory,
    );
    if (isTransfer) {
      return;
    }

    const categoryFlow = getCategoryFlow(parentName);
    categoryFlow.leafExpected.set(
      leafName,
      (categoryFlow.leafExpected.get(leafName) ?? 0) + item.amount,
    );
  });

  categoryFlowNets.forEach(({ leafNets, leafCounts, leafExpected }) => {
    leafExpected.forEach((_, leafName) => {
      if (!leafNets.has(leafName)) {
        leafNets.set(leafName, 0);
      }
    });
    leafNets.forEach((_, leafName) => {
      if (!leafCounts.has(leafName)) {
        leafCounts.set(leafName, 0);
      }
    });
  });

  // A leaf's flow is its paid net plus what is still expected, as a budget's
  // projected amount is. The expected part is the share of that flow that
  // comes from expected transactions going the same way.
  const splitLeafFlow = (actual: number, expectedAmount: number) => {
    const total = actual + expectedAmount;
    const expectedPart =
      Math.sign(expectedAmount) === Math.sign(total)
        ? Math.min(Math.abs(expectedAmount), Math.abs(total))
        : 0;
    return {
      total,
      actualPart: Math.abs(total) - expectedPart,
      expectedPart,
    };
  };

  categoryFlowNets.forEach(
    ({ parentName, leafNets, leafCounts, leafExpected }) => {
      const leafFlows = [...leafNets.entries()].map(([leafName, net]) => ({
        leafName,
        ...splitLeafFlow(net, leafExpected.get(leafName) ?? 0),
      }));
      const positiveChildren = leafFlows.filter(({ total }) => total > 0);
      const negativeChildren = leafFlows.filter(({ total }) => total < 0);

      // A category can have income in one subcategory and expenses in another.
      // It is then split into two nodes, "(income)" and "(expense)".
      if (positiveChildren.length > 0) {
        const branchName =
          negativeChildren.length > 0
            ? `${parentName} (${labels.income})`
            : parentName;
        const branchActual = positiveChildren.reduce(
          (total, { actualPart }) => total + actualPart,
          0,
        );
        const branchExpected = positiveChildren.reduce(
          (total, { expectedPart }) => total + expectedPart,
          0,
        );
        const branchTransactionCount = positiveChildren.reduce(
          (total, { leafName }) => total + (leafCounts.get(leafName) ?? 0),
          0,
        );

        incomeTotal += branchActual + branchExpected;
        markNode(branchName, 1, undefined, {
          flowType: "income",
          transactionCount: branchTransactionCount,
          expectedAmount: branchExpected,
        });
        markNode(labels.cashAvailable, 2);
        positiveChildren.forEach(({ leafName, actualPart, expectedPart }) => {
          const transactionCount = leafCounts.get(leafName) ?? 0;
          markNode(leafName, 0, branchName, {
            flowType: "income",
            parentName: branchName,
            transactionCount,
            expectedAmount: expectedPart,
          });
          addLink(leafName, branchName, actualPart, transactionCount, "income");
          addLink(leafName, branchName, expectedPart, 0, "income", true);
        });
        addLink(
          branchName,
          labels.cashAvailable,
          branchActual,
          branchTransactionCount,
          "income",
        );
        addLink(
          branchName,
          labels.cashAvailable,
          branchExpected,
          0,
          "income",
          true,
        );
      }

      if (negativeChildren.length > 0) {
        const branchName =
          positiveChildren.length > 0
            ? `${parentName} (${labels.expense})`
            : parentName;
        const branchActual = negativeChildren.reduce(
          (total, { actualPart }) => total + actualPart,
          0,
        );
        const branchExpected = negativeChildren.reduce(
          (total, { expectedPart }) => total + expectedPart,
          0,
        );
        const branchTransactionCount = negativeChildren.reduce(
          (total, { leafName }) => total + (leafCounts.get(leafName) ?? 0),
          0,
        );

        expenseTotal += branchActual + branchExpected;
        markNode(labels.cashAvailable, 2);
        markNode(branchName, 3, undefined, {
          flowType: "expense",
          transactionCount: branchTransactionCount,
          expectedAmount: branchExpected,
        });
        negativeChildren.forEach(({ leafName, actualPart, expectedPart }) => {
          const transactionCount = leafCounts.get(leafName) ?? 0;
          markNode(leafName, 4, branchName, {
            flowType: "expense",
            parentName: branchName,
            transactionCount,
            expectedAmount: expectedPart,
          });
          addLink(
            branchName,
            leafName,
            actualPart,
            transactionCount,
            "expense",
          );
          addLink(branchName, leafName, expectedPart, 0, "expense", true);
        });
        addLink(
          labels.cashAvailable,
          branchName,
          branchActual,
          branchTransactionCount,
          "expense",
        );
        addLink(
          labels.cashAvailable,
          branchName,
          branchExpected,
          0,
          "expense",
          true,
        );
      }
    },
  );

  const transferIncomeParent = `${transferCategoryName} (${labels.income})`;
  const transferExpenseParent = `${transferCategoryName} (${labels.expense})`;
  transferChildNets.forEach((net, childName) => {
    if (net === 0) {
      return;
    }

    const transferChildTotalName =
      childName === transferCategoryName
        ? `${childName} (${labels.total})`
        : childName;
    const absoluteNet = Math.abs(net);
    const transactionCount = transferChildCounts.get(childName) ?? 0;

    if (net > 0) {
      incomeTotal += net;
      markNode(transferIncomeParent, 1, undefined, {
        flowType: "income",
        transactionCount,
      });
      markNode(transferChildTotalName, 0, transferIncomeParent, {
        flowType: "income",
        parentName: transferIncomeParent,
        transactionCount,
      });
      markNode(labels.cashAvailable, 2);
      addLink(
        transferChildTotalName,
        transferIncomeParent,
        net,
        transactionCount,
        "income",
      );
      addLink(
        transferIncomeParent,
        labels.cashAvailable,
        net,
        transactionCount,
        "income",
      );
    } else {
      expenseTotal += absoluteNet;
      markNode(labels.cashAvailable, 2);
      markNode(transferExpenseParent, 3, undefined, {
        flowType: "expense",
        transactionCount,
      });
      markNode(transferChildTotalName, 4, transferExpenseParent, {
        flowType: "expense",
        parentName: transferExpenseParent,
        transactionCount,
      });
      addLink(
        labels.cashAvailable,
        transferExpenseParent,
        absoluteNet,
        transactionCount,
        "expense",
      );
      addLink(
        transferExpenseParent,
        transferChildTotalName,
        absoluteNet,
        transactionCount,
        "expense",
      );
    }
  });

  // Rollover balances carried into the period: unspent money joins the income
  // side as an extra source, and a carried-in deficit is an extra outflow.
  const rolloverBranch = labels.rollover;
  const rolloverDeficitBranch = `${labels.rollover} (${labels.deficit})`;
  rollovers.forEach(({ name, amount }) => {
    if (amount === 0) {
      return;
    }

    const leafName = `${name} (${labels.rollover})`;
    markNode(labels.cashAvailable, 2);

    if (amount > 0) {
      incomeTotal += amount;
      markNode(rolloverBranch, 1, undefined, { flowType: "income" });
      markNode(leafName, 0, rolloverBranch, {
        flowType: "income",
        parentName: rolloverBranch,
      });
      addLink(leafName, rolloverBranch, amount, 0, "income");
      addLink(rolloverBranch, labels.cashAvailable, amount, 0, "income");
    } else {
      const deficit = Math.abs(amount);
      expenseTotal += deficit;
      markNode(rolloverDeficitBranch, 3, undefined, { flowType: "expense" });
      markNode(leafName, 4, rolloverDeficitBranch, {
        flowType: "expense",
        parentName: rolloverDeficitBranch,
      });
      addLink(
        labels.cashAvailable,
        rolloverDeficitBranch,
        deficit,
        0,
        "expense",
      );
      addLink(rolloverDeficitBranch, leafName, deficit, 0, "expense");
    }
  });

  // Both sides of the chart have to add up, so the difference becomes a surplus
  // or a deficit.
  if (incomeTotal > expenseTotal) {
    markNode(labels.cashAvailable, 2);
    markNode(labels.surplus, 3, undefined, { flowType: "surplus" });
    addLink(
      labels.cashAvailable,
      labels.surplus,
      incomeTotal - expenseTotal,
      0,
      "surplus",
    );
  } else if (expenseTotal > incomeTotal) {
    markNode(labels.deficit, 1, undefined, { flowType: "deficit" });
    markNode(labels.cashAvailable, 2);
    addLink(
      labels.deficit,
      labels.cashAvailable,
      expenseTotal - incomeTotal,
      0,
      "deficit",
    );
  }

  const incomingFlowTotals = new Map<string, number>();
  const outgoingFlowTotals = new Map<string, number>();
  links.forEach(({ source, target, value }) => {
    outgoingFlowTotals.set(
      source,
      (outgoingFlowTotals.get(source) ?? 0) + value,
    );
    incomingFlowTotals.set(
      target,
      (incomingFlowTotals.get(target) ?? 0) + value,
    );
  });

  // The larger of what goes in and out, used to sort the nodes by size.
  const nodeFlowTotals = new Map<string, number>();
  nodeNames.forEach((name) => {
    nodeFlowTotals.set(
      name,
      Math.max(
        incomingFlowTotals.get(name) ?? 0,
        outgoingFlowTotals.get(name) ?? 0,
      ),
    );
  });

  const compareByFlow = (left: string, right: string) => {
    const flowDifference =
      (nodeFlowTotals.get(right) ?? 0) - (nodeFlowTotals.get(left) ?? 0);
    return flowDifference !== 0 ? flowDifference : left.localeCompare(right);
  };

  // Sort by column, then by the size of the group so that a category's
  // subcategories stay together, then by the node's own size.
  nodeNames.sort((left, right) => {
    const layerDifference =
      (nodeLayers.get(left) ?? 0) - (nodeLayers.get(right) ?? 0);
    if (layerDifference !== 0) {
      return layerDifference;
    }

    const groupDifference = compareByFlow(
      nodeGroups.get(left) ?? left,
      nodeGroups.get(right) ?? right,
    );
    if (groupDifference !== 0) {
      return groupDifference;
    }

    return compareByFlow(left, right);
  });

  // Links refer to nodes by position, and sorting changed the positions.
  nodeNames.forEach((name, index) => nodeIndexes.set(name, index));

  return {
    nodes: nodeNames.map((name) => ({
      name,
      ...nodeMetadata.get(name),
    })),
    links: Array.from(links.values()).map((link) => ({
      source: nodeIndexes.get(link.source)!,
      target: nodeIndexes.get(link.target)!,
      value: link.value,
      transactionCount: link.transactionCount,
      flowType: link.flowType,
      ...(link.isExpected ? { isExpected: true } : {}),
    })),
    totalIncome: incomeTotal,
    totalSpending: expenseTotal,
  };
};

interface MonthlySpendingData {
  month: string;
  total: number;
}

export const buildMonthlySpendingChartData = (
  months: Date[],
  transactions: ITransaction[],
  invertData: boolean,
): MonthlySpendingData[] => {
  const monthlySpendingChartData: MonthlySpendingData[] = [];
  months.forEach((month) => {
    const transactionsForMonth = getTransactionsForMonth(transactions, month);

    monthlySpendingChartData.push({
      month: month.toLocaleString("default", {
        month: "numeric",
        year: "2-digit",
      }),
      total:
        transactionsForMonth.reduce(
          (acc, transaction) => acc + transaction.amount,
          0,
        ) * (invertData ? -1 : 1),
    });
  });
  return monthlySpendingChartData;
};
