import { BodyText } from "@teelur/budget-board-ui";
import { SignDisplay } from "~/helpers/currency";
import { BarChart } from "@mantine/charts";
import { Group, Skeleton } from "@mantine/core";
import React from "react";
import { DatesRangeValue } from "@mantine/dates";
import ChartTooltip from "~/components/Charts/ChartTooltip/ChartTooltip";
import { useSensitiveAmountFormatter } from "~/hooks/useSensitiveAmountFormatter";
import { useTranslation } from "react-i18next";
import { useLocale } from "~/providers/LocaleProvider/LocaleProvider";
import { DateString, toDateString } from "~/helpers/datetime";
import {
  buildValueChartData,
  buildValueChartSeries,
  IItem,
  IValue,
} from "./helpers/valueChart";

interface ValueChartProps {
  items: IItem[];
  values: IValue[];
  dateRange: DatesRangeValue<string>;
  isPending?: boolean;
  invertYAxis?: boolean;
}

const ValueChart = (props: ValueChartProps): React.ReactNode => {
  const { t } = useTranslation();
  const { dayjs, dateFormat } = useLocale();
  const formatSensitiveAmount = useSensitiveAmountFormatter();

  const chartSeries = buildValueChartSeries(props.items);

  const chartValueFormatter = (value: number): string => {
    return formatSensitiveAmount(value, SignDisplay.Auto, undefined, 0);
  };

  const chartValues = React.useMemo(() => {
    const start = toDateString(
      props.dateRange[0] ?? dayjs().subtract(1, "month").toDate(),
    );
    const end = toDateString(props.dateRange[1] ?? new Date());

    return props.values.filter(({ date }) => date >= start && date <= end);
  }, [props.values, props.dateRange, dayjs]);

  const dateLabelFormatter = React.useCallback(
    (date: DateString): string => dayjs(date).format(dateFormat),
    [dayjs, dateFormat],
  );

  if (props.isPending) {
    return <Skeleton height={425} radius="lg" />;
  }

  if (props.items?.length === 0 || props.values?.length === 0) {
    return (
      <Group justify="center" p="0.5rem">
        <BodyText tone="muted" size="sm">
          {t("no_data_available")}
        </BodyText>
      </Group>
    );
  }

  return (
    <BarChart
      h={400}
      w="100%"
      data={buildValueChartData(
        chartValues,
        dateLabelFormatter,
        props.invertYAxis,
      )}
      series={chartSeries}
      dataKey="date"
      type="stacked"
      withLegend
      tooltipAnimationDuration={200}
      tooltipProps={{
        content: ({ label, payload }) => (
          <ChartTooltip
            label={label}
            payload={payload}
            series={chartSeries}
            valueFormatter={chartValueFormatter}
            includeTotal
          />
        ),
      }}
      valueFormatter={chartValueFormatter}
    />
  );
};

export default ValueChart;
