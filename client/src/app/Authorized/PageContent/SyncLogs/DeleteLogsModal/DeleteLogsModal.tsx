import { Group, Stack } from "@mantine/core";
import { BodyText, Button, Modal } from "@teelur/budget-board-ui";
import React from "react";
import { useTranslation } from "react-i18next";

interface DeleteLogsModalProps {
  isOpen: boolean;
  onClose: () => void;
  title: string;
  message: string;
  isPending: boolean;
  onConfirm: () => void;
}

const DeleteLogsModal = (props: DeleteLogsModalProps): React.ReactNode => {
  const { t } = useTranslation();

  return (
    <Modal opened={props.isOpen} onClose={props.onClose} title={props.title}>
      <Stack gap="1rem">
        <BodyText tone="secondary" size="sm">
          {props.message}
        </BodyText>
        <Group justify="flex-end">
          <Button
            variant="ghost"
            color="muted"
            size="sm"
            onClick={props.onClose}
          >
            {t("cancel")}
          </Button>
          <Button
            variant="filled"
            color="error"
            size="sm"
            loading={props.isPending}
            onClick={props.onConfirm}
          >
            {t("delete")}
          </Button>
        </Group>
      </Stack>
    </Modal>
  );
};

export default DeleteLogsModal;
