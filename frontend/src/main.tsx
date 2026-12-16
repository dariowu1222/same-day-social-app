import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { HashRouter } from 'react-router-dom'
import App from './app/App.tsx'
import { ThemeProvider } from './shared/theme/ThemeContext.tsx'
import { AuthProvider } from './features/auth/AuthContext.tsx'
import { ChatRealtimeProvider } from './features/chat/ChatRealtimeContext.tsx'
import { installErrorReporter } from './shared/lib/errorReporter.ts'
import './styles/global.css'

// 要在畫面開始畫之前掛上：第一次繪製就壞掉的錯誤正是最需要知道的
installErrorReporter()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <HashRouter>
      <ThemeProvider>
        <AuthProvider>
          {/* 即時連線要跨分頁存活，否則人不在聊天頁時收不到新訊息、未讀紅點不會動 */}
          <ChatRealtimeProvider>
            <App />
          </ChatRealtimeProvider>
        </AuthProvider>
      </ThemeProvider>
    </HashRouter>
  </StrictMode>,
)
