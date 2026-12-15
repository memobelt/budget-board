import { useQuery } from "@tanstack/react-query";
import { AxiosResponse } from "axios";
import { syncLogsQueryKey } from "~/helpers/requests";
import { ISyncLogResponse } from "~/models/syncLog";
import { useAuth } from "~/providers/AuthProvider/AuthProvider";

export const useSyncLogsQuery = () => {
  const { request } = useAuth();

  return useQuery({
    queryKey: [syncLogsQueryKey],
    queryFn: async (): Promise<ISyncLogResponse[]> => {
      const res: AxiosResponse = await request({
        url: "/api/syncLog",
        method: "GET",
      });

      return res.data as ISyncLogResponse[];
    },
  });
};
