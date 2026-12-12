-- run: select * from string_demo('Hello World')
create procedure string_demo (s varchar(50)) returns (u varchar(50), l integer, r varchar(50), pos integer)
as
begin
  u = upper(s);
  l = char_length(s);
  r = reverse(s);
  pos = position('World' in s);
  suspend;
end
