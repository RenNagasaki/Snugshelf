import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { RouterProvider } from '@tanstack/react-router';
import { readRuntimeConfig } from './config/runtimeConfig';
import { initI18n } from './i18n';
import { createAppRouter } from './router';

const config = readRuntimeConfig();
const router = createAppRouter(config.baseUrl);
const queryClient = new QueryClient();

const rootElement = document.getElementById('root');
if (rootElement === null) throw new Error('#root fehlt in index.html');

void initI18n().then((i18n) => {
  document.documentElement.lang = i18n.language;
  createRoot(rootElement).render(
    <StrictMode>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </StrictMode>,
  );
});
