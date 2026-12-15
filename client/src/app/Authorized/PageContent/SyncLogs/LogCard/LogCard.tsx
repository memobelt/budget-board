import { Group, Stack } from "@mantine/core";
import { Badge, BodyText, CaptionText, Card } from "@teelur/budget-board-ui";
import { ChevronRightIcon } from "lucide-react";
import React from "react";
import { useTranslation } from "react-i18next";
import { Link } from "react-router";
import { ISyncLogResponse } from "~/models/syncLog";
import { useLocale } from "~/providers/LocaleProvider/LocaleProvider";

interface LogCardProps {
  log: ISyncLogResponse;
}

const LogCard = (props: LogCardProps): React.ReactNode => {
  const { t } = useTranslation();
  const { dayjs, longDateFormat } = useLocale();

  return (
    <Card
      component={Link}
      to={`/logs/${props.log.id}`}
      hoverable
      style={{ textDecoration: "none" }}
    >
      <Group justify="space-between" gap="0.5rem" wrap="nowrap">
        <Stack gap={0} style={{ minWidth: 0 }}>
          <BodyText tone="primary" size="md" fw={500}>
            {dayjs(props.log.date).format(longDateFormat)}
          </BodyText>
          <CaptionText tone="secondary">
            {[
              t("log_account_count", { count: props.log.accountCount }),
              t("log_last_synced", {
                time: dayjs(props.log.lastEntryAt).format("LT"),
              }),
            ].join(" · ")}
          </CaptionText>
        </Stack>
        <Group gap="0.5rem" wrap="nowrap">
          {props.log.newCount > 0 && (
            <Badge color="success" variant="light" size="sm">
              {t("log_new_count", { count: props.log.newCount })}
            </Badge>
          )}
          <ChevronRightIcon
            size="1rem"
            color="var(--bbui-color-text-muted)"
            style={{ flexShrink: 0 }}
          />
        </Group>
      </Group>
    </Card>
  );
};

export default LogCard;
