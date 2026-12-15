import { NotificationType, showNotification } from "~/helpers/notifications";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { AxiosError } from "axios";
import { syncLogsQueryKey, translateAxiosError } from "~/helpers/requests";
import { useAuth } from "~/providers/AuthProvider/AuthProvider";

export const useDeleteAllSyncLogsMutation = () => {
  const queryClient = useQueryClient();
  const { request } = useAuth();

  return useMutation({
    mutationFn: async () =>
      await request({
        url: "/api/syncLog",
        method: "DELETE",
      }),
    // Some logs can already be gone when it fails partway, so the list is refreshed either way.
    // Not awaited, so the dialog closes before the number of logs in it changes.
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: [syncLogsQueryKey] });
    },
    onError: (error: AxiosError) =>
      showNotification({
        type: NotificationType.Error,
        message: translateAxiosError(error),
      }),
  });
};
