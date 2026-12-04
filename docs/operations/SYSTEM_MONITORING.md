# System monitoring integrations

The admin system monitor reads operational data from the HuTube API on Render and from each provider's read API. Store credentials in the HuTube API service's Environment settings on Render.

## Render API environment

Set these variables on the API service and redeploy the service so it loads the new values.

| Variable | Used for | Where to get it |
| --- | --- | --- |
| `RENDER_API_KEY` | Memory usage and memory limit for the running API instance | Render API key with access to the HuTube workspace metrics |
| `NEON_API_KEY` | Current month compute usage | Create a Neon API key with read access |
| `NEON_ORG_ID` | Selects the Neon organization | Neon organization settings |
| `NEON_PROJECT_ID` | Selects this Neon project | Neon project settings or project URL |
| `UPSTASH_EMAIL` | Upstash Developer API authentication | Email used by the Upstash account |
| `UPSTASH_API_KEY` | Redis plan and usage API | Upstash Console → Account → Developer API; use a read-only key |
| `UPSTASH_REDIS_DATABASE_ID` | Selects the Redis database | Upstash database details |
| `CLOUDFLARE_API_TOKEN` | R2 bucket usage | Cloudflare API token with Account Analytics Read permission |

The existing `UPSTASH_REDIS_REST_URL` and `UPSTASH_REDIS_REST_TOKEN` remain the Redis connection and health-check credentials. They do not grant access to the Upstash account usage API.

Render supplies `RENDER`, `RENDER_SERVICE_ID`, and `RENDER_INSTANCE_ID` automatically. The monitor matches memory metrics to that service and instance.

## What the monitor records

- Neon database size, active connections, and the PostgreSQL connection limit are queried directly from the connected database. Neon monthly compute usage comes from the Neon Consumption API; Neon only exposes that endpoint to supported plans.
- Upstash current storage, database limits, and current-month request totals come from the Upstash Developer API.
- The resource panel shows used memory, the limit, and remaining headroom for the API instance on Render. The API process memory signal is shown separately in the alerts tab.
- The frontend check probes the configured user and admin web URLs.
- API request traffic is collected in process memory for up to 24 hours and resets on an API restart. Direct Recommendation Service requests are not included.
- Cloudflare R2 usage continues to come from Cloudflare Analytics.
- Failed video uploads, failed rendition processing, SePay webhook outcomes, administrator actions, and alert state transitions are written to `audit_logs` and shown in recent activity.

The page refreshes every minute. Render memory is cached for one minute, Upstash usage for five minutes, and Neon consumption for 15 minutes. When the Neon plan limits the consumption endpoint, the monitor still reads database size and connections directly. [Render memory metrics](https://api-docs.render.com/reference/get-memory), [Neon consumption API](https://api-docs.neon.tech/reference/getconsumptionhistoryperprojectv2), and [Upstash database stats](https://upstash.com/docs/devops/developer-api/redis/get_database_stats).
